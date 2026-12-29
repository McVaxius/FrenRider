using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FrenRider.Models;

namespace FrenRider.Services;

/// <summary>
/// Manages IPC communication with GodMod/BMR/VBM to create and activate autorotation presets.
/// Loads FrenRider preset JSONs from data\bm and pushes them via IPC when requested.
/// </summary>
public class AutorotIpcService : IDisposable
{
    internal const string DaedalusIsEnabledChannel = "Daedalus.IsEnabled";
    internal const string DaedalusSetEnabledChannel = "Daedalus.SetEnabled";
    internal const string GmcSuiteReadyChannel = "BMRVariantLoader.Suite.IsReady.v1";
    internal const string GmcSuiteEnsureChannel = "BMRVariantLoader.Suite.Ensure.v1";

    internal string? ReadAutomationProvider()
    {
        var hosts = BossModExternalAutomationSnapshotProvider.LoadedBossModHosts(pluginInterface);
        if (hosts.Length != 1) return null;

        var host = hosts[0].InternalName;
        if (host == "GodMod") return host;
        return BossModExternalAutomationSnapshotProvider.IsRebornHost(host)
            && pluginInterface.InstalledPlugins.Any(plugin => plugin.IsLoaded && plugin.InternalName == "BMRVariantLoader")
            ? "BMR" : null;
    }

    internal string? ReadJobStoneProvider()
    {
        try
        {
            var host = ReadAutomationProvider();
            if (host == null || host == "BMR" && !pluginInterface.GetIpcSubscriber<bool>(GmcSuiteReadyChannel).InvokeFunc())
                return null;

            _ = pluginInterface.GetIpcSubscriber<bool>("BossMod.Presets.GetForceDisabled").InvokeFunc();
            return host;
        }
        catch { return null; }
    }

    public enum RsrStateCommandType : byte
    {
        Off,
        Auto,
        TargetOnly,
        Manual,
        AutoDuty,
        Henched,
        PvP,
    }

    public enum RsrOtherCommandType : byte
    {
        Settings,
        Rotations,
        DutyRotations,
        DoActions,
        ToggleActions,
        NextAction,
    }

    public enum RsrTargetHostileType : byte
    {
        AllTargetsCanAttack,
        TargetsHaveTarget,
        AllTargetsWhenSoloInDuty,
        AllTargetsWhenSolo,
        SoloDeepDungeonSmart,
    }

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IPluginLog log;
    private BossModSettingsOwnership? ownedSettings;
    private WeakReference<object>? ownedProvider;
    private (string Account, string Character, CharacterConfig Config, string Provider) ownedIdentity;
    private bool cleanupStarted;
    private bool cleanupFailed;
    private BossModRuntimePresetState? cleanupRuntimeExpected;
    private BossModRuntimePresetState? cleanupRuntimeTarget;
    private bool warnedMissingDhogHealers;
    private bool? observedPlayerDead;
    private (CombatSettingsSnapshot Selection, BossModSettingsSnapshot Runtime, BossModSettingsOwnership Owner, bool InCombat)? livingDeathBaseline;
    private (CombatSettingsSnapshot Selection, BossModSettingsSnapshot Runtime, BossModSettingsOwnership Owner, bool Cleared)? pendingDeathRecovery;

    internal const string MissingDhogHealerRotations = "Could not find God Mod Companion rotations";
    private static readonly string[] DhogHealerJobs = { "WHM", "SCH", "AST", "SGE" };
    private const string DhogModulePrefix = "BMRVariantModulePack.Autorotation.Dhog.Dhog";

    private static readonly string[] PresetFileNames =
    {
        "FRENRIDER - TANK.json",
        "FRENRIDER - MELEE.json",
        "FRENRIDER - RANGED.json",
        "passive - tank.json",
        "passive - melee.json",
        "passive - ranged.json",
    };

    public string LastStatus { get; private set; } = "";
    internal bool PackagedPresetRefreshPending { get; private set; } = true;

    public AutorotIpcService(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.log = log;
    }

    public BossModPresetCatalog ReadPresetCatalog(string rotationProvider)
    {
        var provider = GetBossModProvider(rotationProvider);
        if (!TryGetLiveBossMod(provider, out var instance, out var assembly, out var detail))
            return BossModPresetCatalog.Unavailable(provider, detail);
        try
        {
            var presets = IsNativeBossModProvider(provider) ? LiveMember(instance!, "_presetDB") : null;
            if (presets is null && ReadRotationDatabase(provider, instance!, assembly!) is { } rotationDatabase)
                presets = LiveMember(rotationDatabase, "Presets");
            if (presets is null || LiveMember(presets, "AllPresets") is not IEnumerable visible
                || LiveMember(presets, "DefaultPresets") is not IEnumerable defaults
                || LiveMember(presets, "UserPresets") is not IEnumerable users)
                return BossModPresetCatalog.Unavailable(provider, "The running provider's complete preset database is unavailable.");
            return ReadPresetCatalog(provider, visible, defaults, users);
        }
        catch (Exception ex)
        {
            return BossModPresetCatalog.Unavailable(provider, ex.GetBaseException().Message);
        }
    }

    internal static BossModPresetCatalog ReadPresetCatalog(string provider, IEnumerable visible,
        IEnumerable defaults, IEnumerable users)
    {
        var displayed = new List<string>();
        var definitions = new List<string>();
        foreach (var collection in new[] { defaults, users })
        foreach (var preset in collection)
        {
            if (preset is null || LiveMember(preset, "Name") is not string name)
                return BossModPresetCatalog.Unavailable(provider, "A preset definition is unreadable.");
            definitions.Add(name);
        }
        var nativeNames = new List<string>();
        foreach (var preset in visible)
        {
            if (preset is null || LiveMember(preset, "Name") is not string name
                || LiveMember(preset, "HiddenByDefault") is not bool hidden)
                return BossModPresetCatalog.Unavailable(provider, "A displayed preset is unreadable.");
            nativeNames.Add(name);
            if (IsNoPreset(name) || provider == "VBM" && (hidden || name == "VBM Multibox"))
                continue;
            displayed.Add(name);
        }
        displayed.RemoveAll(name => !string.Equals(nativeNames.FirstOrDefault(candidate =>
                string.Equals(candidate, name, StringComparison.CurrentCultureIgnoreCase)), name, StringComparison.Ordinal)
            || IsNativeBossModProvider(provider) && !string.Equals(nativeNames.FirstOrDefault(candidate =>
                string.Equals(candidate.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)), name, StringComparison.Ordinal));
        return new BossModPresetCatalog(provider, true, displayed.Distinct(StringComparer.Ordinal).ToArray(),
            definitions, nativeNames, string.Empty);
    }

    internal static string ResolvePresetSelection(string saved, BossModPresetCatalog catalog)
    {
        if (IsNoPreset(saved) || !catalog.Readable || catalog.DisplayedNames.Count == 0
            || catalog.DefinitionNames.Any(name => string.Equals(name, saved, StringComparison.CurrentCultureIgnoreCase)))
            return saved;
        return catalog.DisplayedNames[0];
    }

    internal static bool IsNoPreset(string? name)
        => string.IsNullOrWhiteSpace(name) || string.Equals(name, "none", StringComparison.OrdinalIgnoreCase);

    internal static string GetBossModProvider(string rotationProvider)
        => rotationProvider switch { "VBM" => "VBM", "GodMod" => "GodMod", _ => "BMR" };

    internal static bool IsNativeBossModProvider(string provider) => provider is "BMR" or "GodMod";

    internal static string ResolveBossModAiCommand(string command, IEnumerable<IExposedPlugin> plugins,
        string rotationProvider = "BMR")
        => (command == "/bmrai" || command.StartsWith("/bmrai ", StringComparison.Ordinal))
            && GetBossModProvider(rotationProvider) == "GodMod"
            ? "/gmai" + command[6..] : command;

    private bool TryGetLiveBossMod(string provider, out object? instance, out Assembly? assembly, out string detail)
    {
        instance = null;
        assembly = null;
        try
        {
            var loaded = BossModExternalAutomationSnapshotProvider.LoadedBossModHosts(pluginInterface);
            var expectedName = provider switch
            {
                "VBM" => "BossMod",
                "GodMod" => "GodMod",
                _ => loaded.Length == 1 && BossModExternalAutomationSnapshotProvider.IsRebornHost(loaded[0].InternalName)
                    ? loaded[0].InternalName : "BossModReborn",
            };
            var selected = BossModExternalAutomationSnapshotProvider.FindLoadedBossModProvider(loaded, expectedName);
            if (loaded.Length != 1 || selected is null)
            {
                detail = loaded.Length > 1 ? "Multiple BossMod providers are loaded; their shared IPC is ambiguous."
                    : $"{provider} is not loaded; select another rotation provider explicitly.";
                return false;
            }
            instance = BossModExternalAutomationSnapshotProvider.FindBossModInstance(pluginInterface, selected, out assembly, out detail);
            return instance is not null && assembly is not null;
        }
        catch (Exception ex)
        {
            detail = ex.GetBaseException().Message;
            return false;
        }
    }

    internal bool IsSelectedBossModAvailable(string rotationProvider)
        => TryGetSelectedBossModInstance(rotationProvider, out _);

    internal bool CanPrepareAutomaticTargetFilterPreset(string provider, string name,
        uint territoryId, uint contentId, ulong playerId, uint job)
    {
        try
        {
            if (!TryReadTargetFilterProvider(provider, out var live, out var rotation)
                || !HasOrdinaryTargetFilterContext(live, rotation, territoryId, contentId, playerId, job)
                || LiveMember(live, "_hints") is not { } hints || !HasNoNativeValue(hints, "ForcedTarget")
                || LiveMember(rotation, "Database") is not { } database
                || LiveMember(database, "Presets") is not { } presets
                || LiveMember(presets, "AllPresets") is not IEnumerable entries)
                return false;

            var preset = entries.Cast<object>().SingleOrDefault(entry => LiveMember(entry, "Name") as string == name);
            var assembly = rotation.GetType().Assembly;
            if (preset is null || !IsTargetFilterPresetSafe(preset, assembly, job))
                return false;

            var current = ReadBossModSettings(provider, assembly);
            return ownedSettings!.CanChangeAi(current) && ownedSettings.CanChangeRuntime(current)
                && (current.ManualTarget is true || !ownedSettings.TargetFilterManualTargetChanged
                    && ownedSettings.CanChangeManualTarget(current.ManualTarget));
        }
        catch { return false; }
    }

    internal bool ConfirmTargetFilterAiOff(string provider)
    {
        try
        {
            return TryReadTargetFilterProvider(provider, out var live, out var rotation)
                && LiveMember(live, "_ai") is { } ai && HasNoNativeValue(ai, "Beh") && HasNoNativeValue(rotation, "Preset")
                && ownedSettings?.OwnedRuntime is { ForceDisabled: false, Names.Count: 0 };
        }
        catch { return false; }
    }

    internal bool ApplyTargetFilterManualTargeting(string provider, Func<string, bool> sendCommand)
    {
        try
        {
            return TryReadTargetFilterProvider(provider, out var live, out var rotation)
                && LiveMember(live, "_ai") is { } ai && HasNoNativeValue(ai, "Beh")
                && ApplyTargetFilterManualTargeting(rotation.GetType().Assembly, sendCommand);
        }
        catch { return false; }
    }

    private bool ApplyTargetFilterManualTargeting(Assembly assembly, Func<string, bool> sendCommand)
        => ReadAiConfig(assembly) is { } config
            && (LiveMember(config, "ManualTarget") is true
                || ownedSettings?.TargetFilterManualTargetChanged == false
                    && ApplyOwnedManualTargeting(true, sendCommand));

    internal bool ConfirmTargetFilterPreset(string provider, string name, uint job)
    {
        try
        {
            if (!TryReadTargetFilterProvider(provider, out var live, out var rotation)
                || LiveMember(live, "_ai") is not { } ai || !HasNoNativeValue(ai, "Beh")
                || ownedSettings?.OwnedRuntime is not { ForceDisabled: false, Names.Count: 1 } runtime
                || runtime.Names[0] != name || LiveMember(rotation, "Preset") is not { } preset
                || LiveMember(preset, "Name") as string != name)
                return false;

            ownedSettings.TargetFilterPreset = new(preset);
            if (ReadAiConfig(rotation.GetType().Assembly) is { } config && LiveMember(config, "ManualTarget") is true
                && IsTargetFilterPresetSafe(preset, rotation.GetType().Assembly, job))
                return true;

            ReleaseTargetFilterPreset(provider, rotation, preset);
            return false;
        }
        catch { return false; }
    }

    internal bool TryApplyAutomaticTargetFilter(string provider, string name, uint territoryId, uint contentId,
        ulong playerId, uint job, bool bossModAiEnabled, Func<string, bool> sendCommand, out bool nativeTargetPending)
    {
        nativeTargetPending = true;
        try
        {
            if (!TryReadTargetFilterProvider(provider, out var live, out var rotation)
                || LiveMember(live, "_ai") is not { } ai
                || !BossModExternalAutomationSnapshotProvider.TryGetInstanceMember(ai, "Beh", out var behavior)
                || !HasOrdinaryTargetFilterContext(live, rotation, territoryId, contentId, playerId, job)
                || LiveMember(live, "_hints") is not { } hints)
                return false;

            var assembly = rotation.GetType().Assembly;
            object preset;
            if (bossModAiEnabled)
            {
                // Native AI can clear the runtime preset while no target is selected.
                // The AI behavior still holds its selected preset in that state.
                if (ownedSettings?.OwnsEnabledAiPreset(name) != true || behavior is null
                    || LiveMember(behavior, "AIPreset") is not { } selected
                    || !ReferenceEquals(selected, LiveMember(ai, "AiPreset"))
                    || !BossModExternalAutomationSnapshotProvider.TryGetInstanceMember(rotation, "Preset", out var runtime)
                    || runtime is not null && !ReferenceEquals(runtime, selected)
                    || ReadAiConfig(assembly) is not { } config || LiveMember(config, "ForbidActions") is not false)
                    return false;
                preset = selected;
            }
            else if (behavior is not null || !TryReadFilterOwnedPreset(rotation, out preset))
            {
                return false;
            }

            if (LiveMember(preset, "Name") as string != name || !IsTargetFilterPresetSafe(preset, assembly, job)
                || !ApplyTargetFilterManualTargeting(assembly, sendCommand))
                return false;

            ApplyTargetFilterEngagement(assembly);

            // Keep native acquisition paused through a pending mechanic or tank protection
            // target. FrenRider leaves that target and native interactions alone.
            nativeTargetPending = !HasNoNativeValue(hints, "ForcedTarget") || !HasNoNativeValue(hints, "InteractWithTarget");
            return true;
        }
        catch { return false; }
    }

    private void ApplyTargetFilterEngagement(Assembly nativeAssembly)
    {
        if (ownedSettings is not { TargetFilterEngagementChecked: false } ownership)
            return;
        ownership.TargetFilterEngagementChecked = true;

        object? config;
        string member;
        try
        {
            if (nativeAssembly.GetType("BossMod.AI.AggroPolicy") is not null)
            {
                config = ReadAiConfig(nativeAssembly, "BossMod.AI.AggroConfig");
                member = "Engage";
            }
            else
            {
                var exposed = BossModExternalAutomationSnapshotProvider.FindLoadedBossModProvider(
                    pluginInterface.InstalledPlugins, "BMRVariantLoader");
                var gmc = exposed is not null
                    ? BossModExternalAutomationSnapshotProvider.FindLivePluginInstance(exposed, out _, out _)
                    : null;
                if (gmc?.GetType().FullName != "BMRVariantLoader.Plugin")
                    return;
                config = LiveMember(gmc, "_configuration");
                if (config?.GetType().FullName != "BMRVariantLoader.Configuration"
                    || config.GetType().Assembly != gmc.GetType().Assembly)
                    return;
                member = "EngageMode";
            }

            if (config is not null)
                ownership.ApplyTargetFilterEngagement(config, member);
        }
        catch { }
    }

    private bool RestoreTargetFilterEngagement()
    {
        try { return ownedSettings?.RestoreTargetFilterEngagement() ?? true; }
        catch (Exception ex)
        {
            LastStatus = $"BossMod engagement restoration failed: {ex.GetBaseException().Message}";
            return false;
        }
    }

    internal void ReleaseTargetFilterPresetIfNeeded(string provider, bool filterEnabled)
    {
        if (!filterEnabled)
            RestoreOwnedAutomaticTargeting(targetFilterOnly: true);
        if (ownedSettings?.TargetFilterPreset is null)
            return;

        try
        {
            if (TryReadTargetFilterProvider(provider, out var live, out var rotation)
                && LiveMember(live, "_ai") is { } ai && HasNoNativeValue(ai, "Beh")
                && TryReadFilterOwnedPreset(rotation, out var preset)
                && (!filterEnabled || LiveMember(rotation, "Planner") is { } planner && LiveMember(planner, "Plan") is not null))
            {
                ReleaseTargetFilterPreset(provider, rotation, preset);
                RestoreOwnedAutomaticTargeting(targetFilterOnly: true);
            }
        }
        catch { }
    }

    private bool TryReadFilterOwnedPreset(object rotation, out object preset)
    {
        preset = null!;
        if (ownedSettings?.OwnedRuntime is not { ForceDisabled: false, Names.Count: 1 } runtime
            || ownedSettings.TargetFilterPreset is not { } reference || !reference.TryGetTarget(out var captured)
            || !ReferenceEquals(captured, LiveMember(rotation, "Preset")) || LiveMember(captured, "Name") as string != runtime.Names[0])
            return false;

        preset = captured;
        return true;
    }

    private void ReleaseTargetFilterPreset(string provider, object rotation, object preset)
    {
        if (!TryReadFilterOwnedPreset(rotation, out var current) || !ReferenceEquals(preset, current))
            return;

        var empty = new BossModRuntimePresetState(false, Array.Empty<string>());
        if (WriteRuntimePreset(provider, empty) && HasNoNativeValue(rotation, "Preset"))
        {
            ownedSettings!.OwnRuntime(empty);
            ownedSettings.TargetFilterPreset = null;
        }
    }

    private bool TryReadTargetFilterProvider(string provider, out object live, out object rotation)
    {
        live = rotation = null!;
        if (!IsNativeBossModProvider(provider) || ownedIdentity.Provider != provider || cleanupStarted || cleanupFailed
            || ownedSettings is null || ownedProvider is null || !ownedProvider.TryGetTarget(out var captured)
            || !TryGetLiveBossMod(provider, out var instance, out var assembly, out _) || !ReferenceEquals(instance, captured)
            || LiveMember(captured, "_rotation") is not { } manager
            || manager.GetType() != assembly!.GetType("BossMod.Autorotation.RotationModuleManager"))
            return false;

        live = captured;
        rotation = manager;
        return true;
    }

    private static bool HasOrdinaryTargetFilterContext(object live, object rotation,
        uint territoryId, uint contentId, ulong playerId, uint job)
        => territoryId != 0 && job is > 0 and < 64
            && LiveMember(live, "_ws") is { } world && LiveMember(world, "IsPvPArea") is false
            && LiveMember(world, "CurrentZone") is ushort zone && zone == territoryId
            && LiveMember(world, "CurrentCFCID") is ushort duty && duty == contentId
            && LiveMember(rotation, "PlayerInstanceId") is ulong nativePlayer && nativePlayer == playerId
            && LiveMember(rotation, "Player") is { } actor && LiveMember(actor, "Class") is Enum nativeJob
            && Convert.ToUInt32(nativeJob) == job
            && LiveMember(live, "_bossmod") is { } boss && HasNoNativeValue(boss, "ActiveModule")
            && LiveMember(live, "_zonemod") is { } area
            && BossModExternalAutomationSnapshotProvider.TryGetInstanceMember(area, "ActiveModule", out var zoneModule)
            && IsTargetFilterZoneCompatible(zoneModule?.GetType().FullName, territoryId, contentId)
            && HasNoNativeValue(rotation, "Planner");

    // Sastasha's native and radar variants report coral switch hints and telegraphs.
    internal static bool IsTargetFilterZoneCompatible(string? zoneType, uint territoryId, uint contentId)
        => zoneType is null || territoryId == 1036 && contentId == 4 && zoneType is
            "BossMod.RealmReborn.Dungeon.D01Sastasha.D01Sastasha"
            or "BMRVariantModulePack.Modules.RealmReborn.Dungeons.Sastasha.SastashaCastRadar";

    private static bool HasNoNativeValue(object value, string member)
        => BossModExternalAutomationSnapshotProvider.TryGetInstanceMember(value, member, out var result) && result is null;

    private static bool IsTargetFilterPresetSafe(object preset, Assembly nativeAssembly, uint job)
    {
        if (job is 0 or >= 64 || LiveMember(preset, "Modules") is not IEnumerable modules)
            return false;

        var hasSupportedModule = false;
        foreach (var module in modules)
        {
            if (module is null || LiveMember(module, "Definition") is not { } definition
                || LiveMember(definition, "Classes") is not { } classes || LiveMember(classes, "Raw") is not ulong mask)
                return false;
            if ((mask & (1UL << (int)job)) == 0)
                continue;
            if (LiveMember(module, "Type") is not Type type || type.Assembly != nativeAssembly
                || !IsTargetFilterCompatibleModule(type.FullName))
                return false;
            hasSupportedModule = true;
        }
        return hasSupportedModule;
    }

    // TankAI only forces a melee-range target when protecting a party member.
    internal static bool IsTargetFilterCompatibleModule(string? typeName) => typeName is
        "BossMod.Autorotation.xan.BLM" or "BossMod.Autorotation.xan.SMN" or "BossMod.Autorotation.xan.PCT"
        or "BossMod.Autorotation.xan.RDM" or "BossMod.Autorotation.xan.AST" or "BossMod.Autorotation.xan.SGE"
        or "BossMod.Autorotation.xan.WHM" or "BossMod.Autorotation.xan.SCH" or "BossMod.Autorotation.xan.DRG"
        or "BossMod.Autorotation.xan.MNK" or "BossMod.Autorotation.xan.NIN" or "BossMod.Autorotation.xan.RPR"
        or "BossMod.Autorotation.xan.SAM" or "BossMod.Autorotation.xan.VPR" or "BossMod.Autorotation.xan.DNC"
        or "BossMod.Autorotation.xan.MCH" or "BossMod.Autorotation.xan.DRK" or "BossMod.Autorotation.xan.GNB"
        or "BossMod.Autorotation.akechi.AkechiPLD" or "BossMod.Autorotation.xan.TankAI"
        or "BossMod.Autorotation.xan.HealerAI" or "BossMod.Autorotation.xan.MeleeAI" or "BossMod.Autorotation.xan.RangedAI"
        or "BossMod.Autorotation.xan.Caster" or "BossMod.Autorotation.xan.PhantomAI" or "BossMod.Autorotation.xan.BozjaAI"
        or "BossMod.Autorotation.VeynWAR" or "BossMod.Autorotation.VeynBRD" or "BossMod.Autorotation.MiscAI.NormalMovement"
        or "BossMod.Autorotation.MiscAI.GoToPositional" or "BossMod.Autorotation.MiscAI.StayCloseToTarget"
        or "BossMod.Autorotation.MiscAI.StayWithinLeylines" or "BossMod.Autorotation.MiscAI.StayCloseToPartyRole";

    internal bool IsBmrAbsent()
    {
        try
        {
            var loaded = BossModExternalAutomationSnapshotProvider.LoadedBossModHosts(pluginInterface);
            // An unreadable or ambiguous inventory cannot establish an optional no-op.
            return loaded.Length <= 1 && loaded.All(plugin => !BossModExternalAutomationSnapshotProvider.IsRebornHost(plugin.InternalName));
        }
        catch { return false; }
    }

    internal bool TryGetSelectedBossModInstance(string rotationProvider, out object? instance)
    {
        if (TryGetLiveBossMod(GetBossModProvider(rotationProvider), out instance, out _, out var detail))
            return true;
        LastStatus = detail;
        return false;
    }

    internal static object? ReadRotationDatabase(string provider, object instance, Assembly assembly)
    {
        if (IsNativeBossModProvider(provider))
            return LiveMember(instance, "_rotationDB");
        var tickType = assembly.GetType("BossMod.Services.TickService");
        var host = LiveMember(instance, "Host");
        if (tickType is null || host is null || LiveMember(host, "Services") is not IServiceProvider services)
            return null;
        // The released provider owns this field; the newer provider registers
        // RotationDatabase directly. Do not resolve a generated constructor field.
        if (tickType.GetField("_rotationDB", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null)
        {
            var tick = services.GetService(tickType);
            return tick?.GetType() == tickType ? LiveMember(tick, "_rotationDB") : null;
        }
        var databaseType = assembly.GetType("BossMod.Autorotation.RotationDatabase");
        var database = databaseType is null ? null : services.GetService(databaseType);
        return database?.GetType() == databaseType ? database : null;
    }

    private static object? LiveMember(object root, string name)
        => BossModExternalAutomationSnapshotProvider.GetInstanceMember(root, name);

    internal static bool IsDhogHealerJob(uint job) => job is 6 or 24 or 28 or 33 or 40;

    internal static IReadOnlySet<string> ReadDhogHealerModules(Type? registry)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public;
            if (registry?.GetField("Modules", flags)?.GetValue(null) is not IDictionary modules
                || registry.GetMethod("FindType", flags, new[] { typeof(string) }) is not { } findType)
                return names;
            foreach (var job in DhogHealerJobs)
            {
                var name = DhogModulePrefix + job;
                if (findType.Invoke(null, new object[] { name }) is Type type
                    && type.FullName == name && modules.Contains(type))
                    names.Add(name);
            }
        }
        catch { names.Clear(); }
        return names;
    }

    internal static bool HasDhogHealers(IReadOnlySet<string> modules)
        => DhogHealerJobs.All(job => modules.Contains(DhogModulePrefix + job));

    internal static string AdaptDhogHealerPreset(string json, bool available)
    {
        if (!available) return json;
        var root = JsonNode.Parse(json)?.AsObject();
        if (root?["Modules"] is not JsonObject modules) return json;
        // The three active packaged presets contain all four healers. Passive
        // presets retain their movement-only behavior and exact definitions.
        if (!DhogHealerJobs.All(job => modules.ContainsKey("BossMod.Autorotation.xan." + job)))
            return json;
        foreach (var job in DhogHealerJobs)
        {
            modules.Remove("BossMod.Autorotation.xan." + job, out var strategies);
            modules[DhogModulePrefix + job] = strategies;
        }
        modules.Remove("BossMod.Autorotation.xan.HealerAI");
        return root!.ToJsonString();
    }

    internal bool PrepareDhogHealerRotations(uint job, string rotationProvider, bool manualPreset,
        Action<string> reportWarning)
    {
        if (!IsNativeBossModProvider(rotationProvider) || manualPreset || !IsDhogHealerJob(job)) return true;
        var available = TryGetLiveBossMod(rotationProvider, out var live, out var assembly, out _)
                        && HasDhogHealers(ReadDhogHealerModules(assembly!.GetType("BossMod.Autorotation.RotationModuleRegistry")));
        if (!available)
        {
            LastStatus = MissingDhogHealerRotations;
            if (!warnedMissingDhogHealers) reportWarning(LastStatus);
            warnedMissingDhogHealers = true;
            return false;
        }
        const string name = "FRENRIDER - RANGED";
        var existing = TryStringIpc("BossMod.Presets.Get", name);
        if (!MatchesDhogHealerPreset(existing, existing, name))
        {
            var bundled = LoadPresetFiles().FirstOrDefault(preset => preset.Name == name)?.Json;
            var repaired = bundled is null ? null : RepairDhogHealerPreset(name, existing, AdaptDhogHealerPreset(bundled, true));
            if (repaired != null && TryGetLiveBossMod(rotationProvider, out var current, out _, out _)
                && ReferenceEquals(live, current) && TryCreatePreset(name, repaired, out _)
                && MatchesDhogHealerPreset(repaired, TryStringIpc("BossMod.Presets.Get", name)))
            {
                warnedMissingDhogHealers = false;
                return true;
            }

            LastStatus = MissingDhogHealerRotations + ": the loaded preset did not retain the expected healer strategies.";
            if (!warnedMissingDhogHealers) reportWarning(LastStatus);
            warnedMissingDhogHealers = true;
            return false;
        }
        warnedMissingDhogHealers = false;
        return true;
    }

    internal bool EnsureCompanionSuite(string provider)
    {
        if (!IsNativeBossModProvider(provider) || !pluginInterface.InstalledPlugins.Any(plugin =>
                plugin.IsLoaded && plugin.InternalName == "BMRVariantLoader"))
            return true;
        if (!TryGetLiveBossMod(provider, out _, out _, out var detail))
        {
            LastStatus = detail;
            return false;
        }

        var backend = provider == "GodMod" ? "GodMod" : "BossModReborn";
        if (TryBoolIpc(GmcSuiteEnsureChannel, backend) != false)
            return true;

        LastStatus = $"GMC could not restore the {backend} rotations and cooldown plans.";
        return false;
    }

    private static string? RepairDhogHealerPreset(string name, string? existing, string bundled)
    {
        if (existing == null) return bundled;
        try
        {
            if (JsonNode.Parse(existing) is not JsonObject saved
                || saved["Name"] is not JsonValue savedName || !savedName.TryGetValue<string>(out var value) || value != name)
                return null;
            if (saved["Modules"] is not JsonObject savedModules)
                return bundled;

            var defaults = JsonNode.Parse(bundled)!["Modules"]!.AsObject();
            foreach (var healer in DhogHealerJobs)
            {
                savedModules.Remove("BossMod.Autorotation.xan." + healer);
                var key = DhogModulePrefix + healer;
                if (savedModules[key] is not JsonArray && defaults[key] is JsonArray strategies)
                    savedModules[key] = strategies.DeepClone();
            }
            savedModules.Remove("BossMod.Autorotation.xan.HealerAI");
            return saved.ToJsonString();
        }
        catch (JsonException) { return null; }
    }

    internal static bool MatchesDhogHealerPreset(string? expectedJson, string? actualJson, string? expectedName = null)
    {
        if (string.IsNullOrWhiteSpace(expectedJson) || string.IsNullOrWhiteSpace(actualJson)) return false;
        try
        {
            using var expected = JsonDocument.Parse(expectedJson);
            using var actual = JsonDocument.Parse(actualJson);
            if (!actual.RootElement.TryGetProperty("Modules", out var modules)
                || modules.ValueKind != JsonValueKind.Object
                || !actual.RootElement.TryGetProperty("Name", out var name)
                || name.ValueKind != JsonValueKind.String || expectedName != null && name.GetString() != expectedName
                || !JsonElement.DeepEquals(expected.RootElement.GetProperty("Name"), name)) return false;
            var expectedModules = expected.RootElement.GetProperty("Modules");
            return !modules.TryGetProperty("BossMod.Autorotation.xan.HealerAI", out _)
                && DhogHealerJobs.All(job => !modules.TryGetProperty("BossMod.Autorotation.xan." + job, out _)
                    && modules.TryGetProperty(DhogModulePrefix + job, out var settings)
                    && settings.ValueKind == JsonValueKind.Array
                    && JsonElement.DeepEquals(expectedModules.GetProperty(DhogModulePrefix + job), settings));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return false; }
    }

    internal bool PrepareOwnedBossModSettings(string rotationProvider, string account, string character,
        CharacterConfig config)
    {
        var provider = GetBossModProvider(rotationProvider);
        var identity = (Account: account, Character: character, Config: config, Provider: provider);
        if (!TryGetLiveBossMod(provider, out var live, out var assembly, out var detail))
        {
            LastStatus = detail;
            return false;
        }
        if (ownedSettings is not null && ownedIdentity.Provider == provider
            && (!ownedProvider!.TryGetTarget(out var captured) || !ReferenceEquals(captured, live)))
        {
            ResetOwnedDeathRecovery();
            RestoreTargetFilterEngagement();
            LastStatus = "BossMod provider reloaded; the departed session cannot be restored into its replacement.";
            log.Warning($"[FrenRider] Owned BossMod settings cleanup was incomplete: {LastStatus}");
            ownedSettings = null;
            ownedProvider = null;
            cleanupStarted = cleanupFailed = false;
            cleanupRuntimeExpected = cleanupRuntimeTarget = null;
        }
        if (ownedSettings is not null && (cleanupStarted || cleanupFailed))
            return false;
        if (ownedSettings is not null && ownedIdentity != identity)
            ReleaseOwnedBossModSettings(ownedIdentity.Config.CleanupMode == FrenRiderCleanupMode.TurnEverythingOff);
        if (cleanupFailed)
            return false;
        if (ownedSettings is null)
        {
            ResetOwnedDeathRecovery();
            ownedIdentity = identity;
            ownedProvider = new WeakReference<object>(live!);
            ownedSettings = new BossModSettingsOwnership(provider, ReadBossModSettings(provider, assembly!));
        }
        return true;
    }

    private bool TryReadOwnedBossModSettings(out BossModSettingsSnapshot snapshot, bool allowCleanup = false)
    {
        snapshot = BossModSettingsSnapshot.Unavailable;
        if (!allowCleanup && (cleanupStarted || cleanupFailed))
            return false;
        if (ownedSettings is null)
        {
            LastStatus = "No owned BossMod settings session.";
            return false;
        }
        if (!TryGetLiveBossMod(ownedIdentity.Provider, out var live, out var assembly, out var detail))
        {
            LastStatus = detail;
            return false;
        }
        if (!ownedProvider!.TryGetTarget(out var captured) || !ReferenceEquals(captured, live))
        {
            LastStatus = "BossMod provider reloaded; the departed session cannot be restored into its replacement.";
            return false;
        }
        snapshot = ReadBossModSettings(ownedIdentity.Provider, assembly!);
        return true;
    }

    private BossModSettingsSnapshot ReadBossModSettings(string provider, Assembly assembly)
    {
        BossModRuntimePresetState? runtime = null;
        try
        {
            var forceDisabled = pluginInterface.GetIpcSubscriber<bool>("BossMod.Presets.GetForceDisabled").InvokeFunc();
            var names = provider == "VBM"
                ? pluginInterface.GetIpcSubscriber<List<string>>("BossMod.Presets.GetActiveList").InvokeFunc()?.ToArray()
                : pluginInterface.GetIpcSubscriber<string>("BossMod.Presets.GetActive").InvokeFunc() is { } active
                    ? new[] { active } : Array.Empty<string>();
            if (names is not null && names.All(name => name is not null))
                runtime = new BossModRuntimePresetState(forceDisabled, forceDisabled ? Array.Empty<string>() : names);
        }
        catch (Exception ex) { log.Debug($"BossMod runtime preset read unavailable: {ex.GetBaseException().Message}"); }
        var node = ReadAiConfig(assembly);
        var selectorName = AiSelectorMember(assembly);
        var storedReadable = IsNativeBossModProvider(provider) && node is not null
            && BossModExternalAutomationSnapshotProvider.TryGetInstanceMember(node, selectorName, out var value)
            && value is null or string;
        var stored = storedReadable ? LiveMember(node!, selectorName) as string : null;
        var aiEnabled = IsNativeBossModProvider(provider) ? BossModExternalAutomationSnapshotProvider.TryGetAiActive(assembly)
            : node is null ? null : LiveMember(node, "Enabled") as bool?;
        var manualTarget = IsNativeBossModProvider(provider) && node is not null
            ? LiveMember(node, "ManualTarget") as bool? : null;
        double? distance = null;
        if (IsNativeBossModProvider(provider))
        {
            try
            {
                var values = pluginInterface.GetIpcSubscriber<List<string>, bool, List<string>>("BossMod.Configuration")
                    .InvokeFunc(new List<string> { "AIConfig", "PreferredDistance" }, false);
                if (TryParsePreferredDistance(values, CultureInfo.CurrentCulture, out var parsed))
                    distance = parsed;
            }
            catch (Exception ex) { log.Debug($"BossMod preferred-distance read unavailable: {ex.GetBaseException().Message}"); }
        }
        return new BossModSettingsSnapshot(runtime, storedReadable, stored, distance, aiEnabled, manualTarget);
    }

    private static object? ReadAiConfig(Assembly assembly, string configTypeName = "BossMod.AI.AIConfig")
    {
        try
        {
            var service = assembly.GetType("BossMod.Service");
            var aiConfigType = assembly.GetType(configTypeName);
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var root = service?.GetProperty("Config", flags)?.GetValue(null) ?? service?.GetField("Config", flags)?.GetValue(null);
            if (root is null || root.GetType().Assembly != assembly || aiConfigType is null)
                return null;
            var getter = root.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .SingleOrDefault(method => method.Name == "Get" && method.IsGenericMethodDefinition
                    && method.GetGenericArguments().Length == 1 && method.GetParameters().Length == 0);
            var node = getter?.MakeGenericMethod(aiConfigType).Invoke(root, null);
            return node?.GetType() == aiConfigType ? node : null;
        }
        catch { }
        return null;
    }

    internal static bool TryParsePreferredDistance(IReadOnlyList<string>? values, CultureInfo culture, out double distance)
    {
        distance = 0;
        return values?.Count == 1 && double.TryParse(values[0], NumberStyles.Float, culture, out distance)
            && double.IsFinite(distance);
    }

    private bool IsExactRuntimePreset(string name)
    {
        try
        {
            var json = pluginInterface.GetIpcSubscriber<string, string>("BossMod.Presets.Get").InvokeFunc(name);
            if (json is null)
                return false;
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("Name", out var value)
                && value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), name, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private bool IsExactAiSelector(string name, BossModPresetCatalog catalog)
        => !string.IsNullOrWhiteSpace(name) && catalog.Readable
            && string.Equals(catalog.NativeNames.FirstOrDefault(candidate =>
                string.Equals(candidate.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)), name, StringComparison.Ordinal);

    private bool IsRestorableAiSelector(string? name, BossModPresetCatalog catalog)
        => !string.IsNullOrEmpty(name) ? IsExactAiSelector(name, catalog)
            : catalog.Readable && !catalog.NativeNames.Any(string.IsNullOrWhiteSpace)
                && (name is null || ReadOwnedEmptySelectorRestore() is not null);

    private static string AiSelectorMember(Assembly assembly)
        => assembly.GetType("BossMod.Autorotation.PlanManager") is not null ? "PresetName" : "AIAutorotPresetName";

    private (object Manager, object Config, FieldInfo Selector, MethodInfo SetPreset, object Modified, MethodInfo Notify)? ReadOwnedEmptySelectorRestore()
    {
        try
        {
            if (!IsNativeBossModProvider(ownedIdentity.Provider) || !TryGetLiveBossMod(ownedIdentity.Provider, out var live, out var assembly, out _)
                || ownedProvider is null || !ownedProvider.TryGetTarget(out var captured) || !ReferenceEquals(captured, live))
                return null;
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public;
            const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var managerType = assembly!.GetType("BossMod.AI.AIManager");
            var manager = managerType?.GetField("Instance", statics)?.GetValue(null);
            var config = ReadAiConfig(assembly);
            var presetType = assembly.GetType("BossMod.Autorotation.Preset");
            if (managerType is null || manager?.GetType() != managerType || config is null || presetType is null
                || !ReferenceEquals(managerType.GetField("_config", statics)?.GetValue(null), config))
                return null;
            var selector = config.GetType().GetField(AiSelectorMember(assembly), instance);
            var setPreset = managerType.GetMethod("SetAIPreset", instance, null, new[] { presetType }, null);
            var modified = LiveMember(config, "Modified");
            var notify = modified?.GetType().GetMethod("Fire", instance, null, Type.EmptyTypes, null);
            return selector is { IsInitOnly: false, IsLiteral: false } && selector.FieldType == typeof(string)
                && setPreset?.ReturnType == typeof(void) && modified is not null && notify?.ReturnType == typeof(void)
                ? (manager!, config, selector, setPreset, modified, notify) : null;
        }
        catch { return null; }
    }

    private bool RestoreEmptyAiSelector()
    {
        if (ReadOwnedEmptySelectorRestore() is not { } access)
            return false;
        try
        {
            access.SetPreset.Invoke(access.Manager, new object?[] { null });
            access.Selector.SetValue(access.Config, string.Empty);
            access.Notify.Invoke(access.Modified, null);
            return ReadOwnedEmptySelectorRestore() is { } after && ReferenceEquals(after.Manager, access.Manager)
                && ReferenceEquals(after.Config, access.Config) && after.Selector.GetValue(after.Config) is "";
        }
        catch (Exception ex) { log.Debug($"BossMod exact empty selector restore unavailable: {ex.GetBaseException().Message}"); return false; }
    }

    internal bool ApplyBossModPreset(string rotationProvider, string presetName)
    {
        if (IsNoPreset(presetName))
            return true;
        var provider = GetBossModProvider(rotationProvider);
        if (!TryGetLiveBossMod(provider, out var live, out var assembly, out var detail))
        {
            LastStatus = detail;
            return false;
        }
        if (!IsExactRuntimePreset(presetName))
        {
            LastStatus = $"{provider} preset '{presetName}' is unavailable by its exact name.";
            return false;
        }

        // FrenRider's selected preset is authoritative. The captured session is
        // only for cleanup; missing or changed original settings cannot veto it.
        var ownership = !cleanupStarted && !cleanupFailed && ownedIdentity.Provider == provider
            && ownedProvider is not null && ownedProvider.TryGetTarget(out var captured)
            && ReferenceEquals(captured, live) ? ownedSettings : null;
        if (IsNativeBossModProvider(provider))
        {
            _ = WriteAiSelector(presetName);
            if (!TryGetLiveBossMod(provider, out var selectedLive, out assembly, out detail)
                || !ReferenceEquals(live, selectedLive))
            {
                LastStatus = "BossMod provider changed during preset selection; the runtime write was not sent.";
                return false;
            }
            var selectorApplied = ReadBossModSettings(provider, assembly!);
            if (!selectorApplied.StoredSelectorReadable || selectorApplied.StoredAiSelector != presetName)
            {
                LastStatus = "BossMod saved AI preset write could not be confirmed.";
                return false;
            }
            if (ReferenceEquals(ownedSettings, ownership))
                ownership?.OwnStoredSelector(presetName);
        }
        var requested = new BossModRuntimePresetState(false, new[] { presetName });
        var submitted = WriteRuntimePreset(provider, requested);
        if (!TryGetLiveBossMod(provider, out var appliedLive, out assembly, out detail)
            || !ReferenceEquals(live, appliedLive))
        {
            LastStatus = "BossMod provider changed during preset selection; its runtime readback could not be confirmed.";
            return false;
        }
        var applied = ReadBossModSettings(provider, assembly!);
        if (BossModRuntimePresetState.Matches(applied.Runtime, requested))
        {
            if (ReferenceEquals(ownedSettings, ownership))
                ownership?.OwnRuntime(requested);
            LastStatus = $"{provider} preset '{presetName}' confirmed.";
            return true;
        }
        LastStatus = submitted ? "BossMod preset write was submitted but its exact readback was not confirmed."
            : "BossMod preset setter is unavailable or rejected the selected name.";
        return false;
    }

    private bool WriteAiSelector(string name)
    {
        try
        {
            pluginInterface.GetIpcSubscriber<string, object>("BossMod.AI.SetPreset").InvokeAction(name);
            return true;
        }
        catch (Exception ex) { log.Debug($"BossMod AI preset setter unavailable: {ex.GetBaseException().Message}"); return false; }
    }

    private bool WriteRuntimePreset(string provider, BossModRuntimePresetState state)
    {
        if (state.ForceDisabled)
            return TryBoolIpc("BossMod.Presets.SetForceDisabled") == true;
        if (provider == "VBM")
            return TryBoolIpc("BossMod.Presets.SetActiveList", state.Names.ToList()) == true;
        return state.Names.Count == 0 ? TryBoolIpc("BossMod.Presets.ClearActive") == true
            : state.Names.Count == 1 && TryBoolIpc("BossMod.Presets.SetActive", state.Names[0]) == true;
    }

    internal bool ApplyOwnedPreferredDistance(Func<string, bool> sendCommand, double requested)
    {
        if (!IsNativeBossModProvider(ownedIdentity.Provider) || !double.IsFinite(requested)
            || !TryReadOwnedBossModSettings(out var before)
            || !ownedSettings!.CanChangeDistance(before.PreferredDistance))
        {
            LastStatus = "Preferred distance retained: its original or current value is unavailable or owned elsewhere.";
            return false;
        }
        var submitted = SendBossModAiCommand($"/bmrai prefdistance {requested.ToString("R", CultureInfo.InvariantCulture)}", sendCommand);
        if (TryReadOwnedBossModSettings(out var after) && after.PreferredDistance == requested)
        {
            ownedSettings!.OwnDistance(requested);
            return true;
        }
        LastStatus = submitted ? "Preferred-distance command was submitted but its readback was not confirmed."
            : "Preferred-distance command dispatch failed.";
        return false;
    }

    internal bool ApplyOwnedAutomaticTargeting(Func<string, bool> sendCommand)
        => ApplyOwnedManualTargeting(false, sendCommand);

    private bool ApplyOwnedManualTargeting(bool manualTarget, Func<string, bool> sendCommand)
    {
        if (!IsNativeBossModProvider(ownedIdentity.Provider) || !TryReadOwnedBossModSettings(out var before))
            return false;
        if (before.ManualTarget == manualTarget)
            return true;
        if (!ownedSettings!.CanChangeManualTarget(before.ManualTarget))
        {
            LastStatus = "BossMod targeting retained: its original or current value is unavailable or owned elsewhere.";
            return false;
        }
        var mode = manualTarget ? "on" : "off";
        var submitted = SendBossModAiCommand($"/bmrai manualtarget {mode}", sendCommand);
        if (TryReadOwnedBossModSettings(out var after) && after.ManualTarget == manualTarget)
        {
            ownedSettings!.OwnManualTarget(manualTarget);
            return true;
        }
        LastStatus = submitted ? "BossMod targeting command was submitted but its readback was not confirmed."
            : "BossMod targeting command dispatch failed.";
        return false;
    }

    internal bool RestoreOwnedAutomaticTargeting(bool targetFilterOnly = false)
    {
        var engagementRestored = RestoreTargetFilterEngagement();
        if (ownedSettings?.OwnedManualTarget is not { } owned || targetFilterOnly && !owned)
            return engagementRestored;
        if (!TryReadOwnedBossModSettings(out var current, allowCleanup: cleanupStarted))
            return false;
        if (current.ManualTarget is null)
        {
            LastStatus = "BossMod targeting restoration retained: current state is unreadable.";
            return false;
        }
        if (owned && current.ManualTarget == false)
            ownedSettings.TargetFilterManualTargetChanged = true;
        if (ownedSettings.GetManualTargetCleanupTarget(current.ManualTarget) is { } originalManualTarget
            && current.ManualTarget != originalManualTarget)
        {
            try
            {
                pluginInterface.GetIpcSubscriber<List<string>, bool, List<string>>("BossMod.Configuration")
                    .InvokeFunc(new List<string> { "AIConfig", "ManualTarget", originalManualTarget.ToString() }, true);
                if (!TryReadOwnedBossModSettings(out var after, allowCleanup: cleanupStarted)
                    || after.ManualTarget != originalManualTarget)
                {
                    LastStatus = "BossMod targeting restoration could not be confirmed.";
                    return false;
                }
            }
            catch { LastStatus = "BossMod targeting restoration endpoint is unavailable."; return false; }
        }
        ownedSettings.ReleaseManualTarget();
        return engagementRestored;
    }

    internal bool SendBossModAiCommand(string command, Func<string, bool> sendCommand,
        string? rotationProvider = null, object? expectedProviderInstance = null)
    {
        var godModCommand = command == "/gmai" || command.StartsWith("/gmai ", StringComparison.Ordinal);
        var provider = godModCommand ? "GodMod"
            : rotationProvider is null ? ownedSettings is null ? "GodMod" : ownedIdentity.Provider
            : GetBossModProvider(rotationProvider);
        var canonical = godModCommand ? "/bmrai" + command[5..] : command;
        var nativeCommand = canonical == "/bmrai" || canonical.StartsWith("/bmrai ", StringComparison.Ordinal);
        if (nativeCommand && !TryGetLiveBossMod(provider, out _, out _, out var detail))
        {
            LastStatus = detail;
            return false;
        }
        var relevant = ownedSettings is not null
            && (canonical is "/bmrai on" or "/bmrai off" or "/vbmai on" or "/vbmai off"
                || canonical.StartsWith("/bmrai follow ", StringComparison.Ordinal)
                || canonical.StartsWith("/vbmai follow ", StringComparison.Ordinal))
            && canonical.StartsWith(ownedIdentity.Provider == "VBM" ? "/vbmai " : "/bmrai ", StringComparison.Ordinal)
            && (!nativeCommand || provider == ownedIdentity.Provider);
        if (relevant && cleanupFailed && !cleanupStarted)
            return false;
        var before = BossModSettingsSnapshot.Unavailable;
        var canObserve = relevant && TryReadOwnedBossModSettings(out before, allowCleanup: cleanupStarted);
        if (relevant && !canObserve)
            return false;
        if (canObserve && !cleanupStarted && !command.EndsWith(" off", StringComparison.Ordinal)
            && (!ownedSettings!.CanChangeRuntime(before) || !ownedSettings.CanChangeAi(before)))
        {
            LastStatus = "BossMod AI retained: its runtime preset or AI state is owned elsewhere.";
            return false;
        }
        if (expectedProviderInstance is not null
            && (!TryGetSelectedBossModInstance(provider, out var live) || !ReferenceEquals(live, expectedProviderInstance)))
        {
            LastStatus = $"{provider} follow command skipped: its provider session changed.";
            return false;
        }
        var submitted = sendCommand(ResolveBossModAiCommand(canonical, pluginInterface.InstalledPlugins, provider));
        if (submitted && canObserve && TryReadOwnedBossModSettings(out var after, allowCleanup: cleanupStarted))
        {
            var enabled = !command.EndsWith(" off", StringComparison.Ordinal);
            if (cleanupStarted && BossModRuntimePresetState.Matches(before.Runtime, cleanupRuntimeExpected)
                && BossModSettingsOwnership.IsAiCommandRuntimeEffect(ownedIdentity.Provider, before, after, enabled))
                cleanupRuntimeExpected = after.Runtime;
            ownedSettings!.ObserveAiCommand(before, after, enabled);
        }
        return submitted;
    }

    internal bool BeginOwnedBossModCleanup(string account, string character)
    {
        ResetOwnedDeathRecovery();
        cleanupStarted = ownedSettings is not null && ownedIdentity.Account == account && ownedIdentity.Character == character;
        cleanupRuntimeExpected = null;
        cleanupRuntimeTarget = null;
        if (!cleanupStarted)
            return !cleanupFailed;
        cleanupFailed = !RestoreTargetFilterEngagement();
        if (!TryReadOwnedBossModSettings(out var current, allowCleanup: true))
        {
            cleanupFailed = true;
            return false;
        }
        cleanupRuntimeExpected = current.Runtime;
        cleanupRuntimeTarget = ownedSettings!.GetRuntimeCleanupTarget(current, turnEverythingOff: false);
        if (ownedSettings.OwnedRuntime is not null && current.Runtime is null)
        {
            LastStatus = "BossMod runtime preset restoration retained: current state is unreadable.";
            cleanupFailed = true;
        }
        if (ownedSettings.OwnedStoredSelector is { } selector
            && current.StoredSelectorReadable && current.StoredAiSelector == selector
            && ownedSettings.Original.StoredSelectorReadable)
        {
            var ownership = ownedSettings;
            var originalSelector = ownership.Original.StoredAiSelector;
            if (!IsRestorableAiSelector(originalSelector, ReadPresetCatalog(ownedIdentity.Provider)))
            {
                LastStatus = "BossMod saved AI selector restoration could not be confirmed.";
                cleanupFailed = true;
            }
            else
            {
                if (originalSelector is "")
                {
                    if (!RestoreEmptyAiSelector())
                    {
                        LastStatus = "BossMod exact empty AI selector restoration could not be confirmed.";
                        cleanupFailed = true;
                        return false;
                    }
                }
                else
                    _ = WriteAiSelector(originalSelector ?? string.Empty);
                if (!TryReadOwnedBossModSettings(out var after, allowCleanup: true)
                    || !ReferenceEquals(ownedSettings, ownership))
                {
                    LastStatus = "BossMod saved AI selector restoration could not be confirmed.";
                    cleanupFailed = true;
                    return false;
                }
                if (after.Runtime is not null && !BossModRuntimePresetState.Matches(cleanupRuntimeExpected, after.Runtime))
                {
                    cleanupRuntimeExpected = after.Runtime;
                    cleanupRuntimeTarget = ownership.GetRuntimeCleanupTarget(after, turnEverythingOff: false);
                }
                current = after;
                if (!after.StoredSelectorReadable || after.StoredAiSelector != originalSelector)
                {
                    LastStatus = "BossMod saved AI selector restoration could not be confirmed.";
                    cleanupFailed = true;
                }
                else
                    ownership.OwnStoredSelector(originalSelector);
            }
        }
        else if (ownedSettings.OwnedStoredSelector is not null && !current.StoredSelectorReadable)
        {
            LastStatus = "BossMod saved AI selector restoration retained: current state is unreadable.";
            cleanupFailed = true;
        }
        if (ownedSettings.OwnedDistance is { } distance && current.PreferredDistance == distance
            && ownedSettings.Original.PreferredDistance is { } originalDistance)
        {
            try
            {
                pluginInterface.GetIpcSubscriber<List<string>, bool, List<string>>("BossMod.Configuration")
                    .InvokeFunc(new List<string> { "AIConfig", "PreferredDistance", originalDistance.ToString("R", CultureInfo.CurrentCulture) }, true);
                if (!TryReadOwnedBossModSettings(out var after, allowCleanup: true) || after.PreferredDistance != originalDistance)
                {
                    LastStatus = "Preferred-distance restoration could not be confirmed.";
                    cleanupFailed = true;
                }
            }
            catch { LastStatus = "Preferred-distance restoration endpoint is unavailable."; cleanupFailed = true; }
        }
        else if (ownedSettings.OwnedDistance is not null && current.PreferredDistance is null)
        {
            LastStatus = "Preferred-distance restoration retained: current state is unreadable.";
            cleanupFailed = true;
        }
        if (!RestoreOwnedAutomaticTargeting())
            cleanupFailed = true;
        return !cleanupFailed;
    }

    internal bool EndOwnedBossModCleanup(bool turnEverythingOff)
    {
        if (!cleanupStarted || ownedSettings is null)
            return !cleanupFailed;
        if (cleanupRuntimeExpected is not null)
        {
            if (!TryReadOwnedBossModSettings(out var current, allowCleanup: true) || current.Runtime is null)
                cleanupFailed = true;
            else if (BossModRuntimePresetState.Matches(current.Runtime, cleanupRuntimeExpected)
                || ownedSettings.MatchesKnownAiRuntimeEffect(cleanupRuntimeExpected, current))
            {
                var target = turnEverythingOff ? new BossModRuntimePresetState(true, Array.Empty<string>()) : cleanupRuntimeTarget;
                if (target is not null && !BossModRuntimePresetState.Matches(current.Runtime, target))
                {
                    var ownership = ownedSettings;
                    var namesAvailable = target.Names.All(IsExactRuntimePreset);
                    if (namesAvailable) WriteRuntimePreset(ownedIdentity.Provider, target);
                    if (!namesAvailable || !TryReadOwnedBossModSettings(out var restored, allowCleanup: true)
                        || !ReferenceEquals(ownedSettings, ownership) || !BossModRuntimePresetState.Matches(restored.Runtime, target))
                    {
                        LastStatus = "BossMod runtime preset cleanup could not be confirmed.";
                        cleanupFailed = true;
                    }
                }
            }
        }
        var succeeded = !cleanupFailed;
        if (succeeded)
        {
            ownedSettings = null;
            ownedProvider = null;
            ownedIdentity = default;
        }
        cleanupStarted = false;
        cleanupRuntimeExpected = null;
        cleanupRuntimeTarget = null;
        return succeeded;
    }

    internal void ReleaseOwnedBossModSettings(bool turnEverythingOff)
    {
        if (ownedSettings is null)
            return;
        var succeeded = BeginOwnedBossModCleanup(ownedIdentity.Account, ownedIdentity.Character);
        succeeded &= EndOwnedBossModCleanup(turnEverythingOff);
        if (!succeeded)
            log.Warning($"[FrenRider] Owned BossMod settings cleanup was incomplete: {LastStatus}");
    }

    internal void ObserveOwnedBossModIdentity(string rotationProvider, string account, string character, CharacterConfig config)
    {
        if (!cleanupStarted && !cleanupFailed && ownedSettings is not null
            && ownedIdentity != (account, character, config, GetBossModProvider(rotationProvider)))
            ReleaseOwnedBossModSettings(ownedIdentity.Config.CleanupMode == FrenRiderCleanupMode.TurnEverythingOff);
    }

    internal void ResetOwnedDeathRecovery()
    {
        observedPlayerDead = null;
        livingDeathBaseline = null;
        pendingDeathRecovery = null;
    }

    internal bool ObserveOwnedDeathRecovery(CombatSettingsSnapshot selection, bool? dead, bool ready,
        bool allowed, bool inCombat)
    {
        if (!allowed || dead is null || !IsNativeBossModProvider(selection.Provider)
            || !selection.Profile.Enabled || selection.BossModAI == 1 || IsNoPreset(selection.Preset)
            || ownedSettings is null || ownedIdentity.Config != selection.Profile
            || ownedIdentity.Provider != GetBossModProvider(selection.Provider)
            || !TryReadOwnedBossModSettings(out var current)
            || !TryGetLiveBossMod(ownedIdentity.Provider, out _, out var assembly, out _)
            || ReadAiConfig(assembly!, "BossMod.Autorotation.AutorotationConfig") is not { } config
            || LiveMember(config, "ClearPresetOnDeath") is not true)
        {
            ResetOwnedDeathRecovery();
            return false;
        }

        static bool SameControls(BossModSettingsSnapshot before, BossModSettingsSnapshot after)
            => before.AiEnabled == true && after.AiEnabled == true
                && before.StoredSelectorReadable && after.StoredSelectorReadable
                && before.StoredAiSelector == after.StoredAiSelector && before.ManualTarget == after.ManualTarget;

        if (dead == true)
        {
            if (observedPlayerDead == false && livingDeathBaseline is { } living
                && living.Selection == selection && ReferenceEquals(living.Owner, ownedSettings)
                && living.InCombat && (current.Runtime is { Names.Count: 0 }
                    || BossModRuntimePresetState.Matches(living.Runtime.Runtime, current.Runtime))
                && SameControls(living.Runtime, current))
                pendingDeathRecovery = (selection, current, ownedSettings, current.Runtime is { Names.Count: 0 });
            else if (pendingDeathRecovery is { } pending
                && pending.Selection == selection && ReferenceEquals(pending.Owner, ownedSettings)
                && SameControls(pending.Runtime, current))
            {
                if ((!pending.Cleared && current.Runtime is { Names.Count: 0 })
                    // Native combat-end clearing can follow native force-disable
                    // while dead. A later false -> true force-disable is newer intent.
                    || (pending.Runtime.Runtime is { ForceDisabled: true, Names.Count: 0 }
                        && current.Runtime is { ForceDisabled: false, Names.Count: 0 } && !inCombat
                        && LiveMember(config, "ClearForceDisableOnCombatEnd") is true))
                    pendingDeathRecovery = (selection, current, ownedSettings, true);
                else if (!BossModRuntimePresetState.Matches(pending.Runtime.Runtime, current.Runtime))
                    pendingDeathRecovery = null;
            }
            else
                pendingDeathRecovery = null;
            livingDeathBaseline = null;
            observedPlayerDead = true;
            return false;
        }

        observedPlayerDead = false;
        if (pendingDeathRecovery is { } recovery)
        {
            if (!recovery.Cleared || recovery.Selection != selection || !ReferenceEquals(recovery.Owner, ownedSettings)
                || !SameControls(recovery.Runtime, current)
                || !BossModRuntimePresetState.Matches(recovery.Runtime.Runtime, current.Runtime))
                pendingDeathRecovery = null;
            else if (!ready)
                return false;
            else
            {
                // Consume before the single attempt. A failed write does not arm
                // another bootstrap, and the native death setting stays unchanged.
                pendingDeathRecovery = null;
                livingDeathBaseline = null;
                if (!IsExactRuntimePreset(selection.Preset) || !TryReadOwnedBossModSettings(out var before)
                    || !ReferenceEquals(recovery.Owner, ownedSettings) || !SameControls(recovery.Runtime, before)
                    || !BossModRuntimePresetState.Matches(recovery.Runtime.Runtime, before.Runtime))
                    return false;
                var requested = new BossModRuntimePresetState(false, new[] { selection.Preset });
                _ = WriteRuntimePreset(ownedIdentity.Provider, requested);
                var restored = TryReadOwnedBossModSettings(out var after) && ReferenceEquals(recovery.Owner, ownedSettings)
                    && SameControls(recovery.Runtime, after) && BossModRuntimePresetState.Matches(after.Runtime, requested);
                if (restored)
                {
                    ownedSettings!.OwnRuntime(requested);
                    log.Information($"[FrenRider] Restored owned {selection.Provider} preset after observed death and revival.");
                }
                else
                    LastStatus = "Owned BossMod death recovery was attempted once; runtime readback was not confirmed.";
                return restored;
            }
        }

        livingDeathBaseline = ready && ownedSettings.OwnedRuntime is not null
            && current.Runtime is { ForceDisabled: false, Names.Count: 1 } active
            && active.Names[0] == selection.Preset && ownedSettings.OwnedStoredSelector == selection.Preset
            && ownedSettings.MatchesOwnedRuntime(current)
            && current.AiEnabled == true && current.StoredSelectorReadable && current.StoredAiSelector == selection.Preset
            ? (selection, current, ownedSettings, inCombat) : null;
        return false;
    }

    internal bool DisableOwnedBossModRuntime()
    {
        if (!TryReadOwnedBossModSettings(out var current) || !ownedSettings!.CanChangeRuntime(current))
            return false;
        var disabled = new BossModRuntimePresetState(true, Array.Empty<string>());
        _ = WriteRuntimePreset(ownedIdentity.Provider, disabled);
        if (!TryReadOwnedBossModSettings(out var after) || !BossModRuntimePresetState.Matches(after.Runtime, disabled))
            return false;
        ownedSettings.OwnRuntime(disabled);
        return true;
    }

    internal bool PauseOwnedVbm(Func<string, bool> sendCommand)
        => ownedIdentity.Provider == "VBM" && PauseOwnedBossMod(sendCommand);

    internal bool TryPauseManagedBossModRotation(string provider, Func<string, bool> sendCommand)
        => ownedIdentity.Provider == provider && ownedSettings?.OwnedRuntime is { ForceDisabled: false }
            && PauseOwnedBossMod(sendCommand);

    internal bool YieldGodModMovementToAds(Func<string, bool> sendCommand)
    {
        const string provider = "GodMod";
        if (ownedIdentity.Provider != provider || !TryReadOwnedBossModSettings(out var before)
            || before.Runtime is not { } preset || before.AiEnabled is null
            || !ownedSettings!.CanChangeAi(before))
            return false;
        if (before.AiEnabled == false)
            return ownedSettings.CanChangeRuntime(before);
        // The native AI clears the active preset at idle while retaining its
        // selected preset. Bring that exact owned preset into the ADS approach.
        var idle = !preset.ForceDisabled && preset.Names.Count == 0
            && before is { StoredSelectorReadable: true, StoredAiSelector: { } selector }
            && ownedSettings.OwnsEnabledAiPreset(selector)
            && ownedSettings.OwnedRuntime is { ForceDisabled: false, Names.Count: 1 } selected
            && selected.Names[0] == selector;
        if (!idle && !ownedSettings.CanChangeRuntime(before))
            return false;
        var desired = idle ? ownedSettings.OwnedRuntime! : preset;
        if (!SendBossModAiCommand("/gmai off", sendCommand)
            || !TryReadOwnedBossModSettings(out var after) || after.AiEnabled != false)
            return false;
        if (BossModRuntimePresetState.Matches(after.Runtime, desired))
            return true;
        // God Mod releases its own preset when its mover stops. Keep the same
        // preset running as autorotation so ADS can approach and pull.
        if (!(idle && BossModRuntimePresetState.Matches(after.Runtime, preset) || ownedSettings!.CanChangeRuntime(after))
            || !WriteRuntimePreset(provider, desired)
            || !TryReadOwnedBossModSettings(out var restored) || !BossModRuntimePresetState.Matches(restored.Runtime, desired))
            return false;
        ownedSettings!.OwnRuntime(desired);
        return true;
    }

    internal bool PauseOwnedBossMod(Func<string, bool> sendCommand)
    {
        // No owned session means there is no native state for us to pause.
        if (ownedSettings is null)
            return true;
        if (!TryReadOwnedBossModSettings(out var current) || current.AiEnabled is null
            || !ownedSettings!.CanChangeRuntime(current) || !ownedSettings.CanChangeAi(current))
            return false;
        if (current.AiEnabled != false)
        {
            var command = ownedIdentity.Provider == "VBM" ? "/vbmai off" : "/bmrai off";
            if (!SendBossModAiCommand(command, sendCommand)
                || !TryReadOwnedBossModSettings(out current) || current.AiEnabled != false)
            {
                LastStatus = "BossMod AI pause could not be confirmed.";
                return false;
            }
        }
        var disabled = new BossModRuntimePresetState(true, Array.Empty<string>());
        if (BossModRuntimePresetState.Matches(current.Runtime, disabled))
        {
            ownedSettings!.OwnRuntime(disabled);
            return true;
        }
        if (DisableOwnedBossModRuntime())
            return true;
        LastStatus = "BossMod runtime pause could not be confirmed.";
        return false;
    }

    internal bool CanResumeOwnedBossModAi()
    {
        if (!TryReadOwnedBossModSettings(out var current))
            return false;
        if (ownedSettings!.CanChangeRuntime(current) && ownedSettings.CanChangeAi(current))
            return true;
        LastStatus = "BossMod AI retained: its runtime preset or AI state is owned elsewhere.";
        return false;
    }

    internal bool CanResumeOwnedVbm()
        => ownedIdentity.Provider == "VBM" && CanResumeOwnedBossModAi();

    /// <summary>
    /// Push the packaged autorot presets into BossMod-compatible rotation plugins.
    /// Tries the current BossMod IPC contract first, then legacy aliases if needed.
    /// </summary>
    internal bool RefreshPackagedPresetsOnLoad(string rotationProvider = "GodMod")
    {
        if (!PackagedPresetRefreshPending)
            return true;
        var provider = GetBossModProvider(rotationProvider);
        if (TryGetLiveBossMod(provider, out _, out _, out var detail))
            return CreatePresets(force: true, rotationProvider: provider);
        LastStatus = $"Bundled preset refresh pending: {detail}";
        return false;
    }

    public bool CreatePresets(bool force = false, string rotationProvider = "GodMod")
    {
        log.Information($"Starting autorot preset push (force={force})");
        var provider = GetBossModProvider(rotationProvider);
        if (!TryGetLiveBossMod(provider, out var live, out var assembly, out var detail))
        {
            LastStatus = detail;
            return false;
        }

        var before = ReadBossModSettings(provider, assembly!);
        if ((ownedSettings is not null && !TryReadOwnedBossModSettings(out before))
            || before.Runtime is null || before.Runtime.Names.Any(name => !IsExactRuntimePreset(name)))
        {
            LastStatus = "Packaged presets retained: the current runtime selection has no verified restoration path.";
            return false;
        }
        var ownership = ownedSettings;
        var runtimeWasOwned = ownership?.CanChangeRuntime(before) == true;

        var presets = LoadPresetFiles();
        if (presets.Count == 0)
        {
            LastStatus = "No packaged presets found";
            log.Warning("Failed to create autorot presets - no packaged presets found");
            return false;
        }

        var created = 0;
        var usedLegacy = false;
        var useDhogHealers = IsNativeBossModProvider(provider)
                            && HasDhogHealers(ReadDhogHealerModules(assembly!.GetType("BossMod.Autorotation.RotationModuleRegistry")));
        foreach (var preset in presets)
        {
            var json = AdaptDhogHealerPreset(preset.Json, useDhogHealers);
            if (TryCreatePreset(preset.Name, json, out var legacy))
                created++;
            usedLegacy |= legacy;
        }

        if (!TryGetLiveBossMod(provider, out var current, out _, out _)
            || !ReferenceEquals(live, current) || !ReferenceEquals(ownership, ownedSettings))
        {
            LastStatus = "Preset refresh unconfirmed: the BossMod provider or ownership changed during the push.";
            return false;
        }
        var previous = before.Runtime!;
        var after = ReadBossModSettings(provider, assembly!);
        if (!BossModRuntimePresetState.Matches(previous, after.Runtime))
        {
            // Modern overwrite preserves native references. Only the legacy path can need
            // removal repair; retain another owner's selection, including an explicit clear.
            if (!usedLegacy || previous.ForceDisabled || after.Runtime is not { ForceDisabled: false } changed
                || !changed.Names.SequenceEqual(previous.Names.Where(name => !presets.Any(p => p.Name == name)), StringComparer.Ordinal))
            {
                LastStatus = "Preset refresh unconfirmed: the runtime selection changed during the push.";
                return false;
            }
            if (runtimeWasOwned)
                ownership!.OwnRuntime(changed);
            _ = WriteRuntimePreset(provider, previous);
            var restored = ReadBossModSettings(provider, assembly!);
            if (!ReferenceEquals(ownership, ownedSettings) || !BossModRuntimePresetState.Matches(restored.Runtime, previous))
            {
                LastStatus = "Packaged presets were refreshed, but the prior runtime selection could not be confirmed.";
                log.Warning(LastStatus);
                return false;
            }
            if (runtimeWasOwned)
                ownership!.OwnRuntime(previous);
        }

        if (created == PresetFileNames.Length)
        {
            LastStatus = "Six BossMod preset writes acknowledged; runtime selection preserved";
            log.Information(LastStatus);
            PackagedPresetRefreshPending = false;
            return true;
        }
        else if (created > 0)
        {
            LastStatus = $"Preset writes partially confirmed ({created}/{PresetFileNames.Length})";
            log.Warning(LastStatus);
        }
        else
        {
            LastStatus = "No BossMod preset writes were confirmed";
            log.Warning(LastStatus);
        }
        return false;
    }

    /// <summary>
    /// Force-activate a preset by name via IPC.
    /// </summary>
    public void ForcePreset(string presetName)
    {
        if (string.IsNullOrWhiteSpace(presetName))
            return;

        var handled = false;

        var result = TryBoolIpc("BossMod.Presets.SetActive", presetName);
        if (result.HasValue)
        {
            if (result.Value)
            {
                log.Information($"Preset '{presetName}' set active via BossMod IPC");
                handled = true;
            }
            else
                log.Warning($"BossMod.Presets.SetActive returned false for preset '{presetName}'");
        }

        result = TryBoolIpc("BossModReborn.Presets.SetActive", presetName);
        if (result.HasValue)
        {
            if (result.Value)
            {
                log.Information($"Preset '{presetName}' set active via BossModReborn IPC");
                handled = true;
            }
            else
                log.Warning($"BossModReborn.Presets.SetActive returned false for preset '{presetName}'");
        }

        var legacyResult = TryStringIpc("BossMod.Presets.ForceSet", presetName);
        if (legacyResult != null)
        {
            LogLegacyPresetResult("BossMod.Presets.ForceSet", presetName, legacyResult);
            handled = true;
        }

        legacyResult = TryStringIpc("BossModReborn.Presets.ForceSet", presetName);
        if (legacyResult != null)
        {
            LogLegacyPresetResult("BossModReborn.Presets.ForceSet", presetName, legacyResult);
            handled = true;
        }

        if (!handled)
            log.Warning($"No BossMod-compatible preset IPC responded while setting preset '{presetName}'");
    }

    /// <summary>
    /// Clear any forced preset.
    /// </summary>
    public void ClearForcedPreset()
    {
        var result = TryBoolIpc("BossMod.Presets.ClearActive");
        if (result.HasValue)
            return;

        result = TryBoolIpc("BossModReborn.Presets.ClearActive");
        if (result.HasValue)
            return;

        TryIpcAction("BossMod.Presets.ForceClear");
        TryIpcAction("BossModReborn.Presets.ForceClear");
    }

    public bool TrySetRsrMode(RsrStateCommandType mode)
        => TrySetRsrMode(mode, null);

    internal bool TrySetRsrMode(RsrStateCommandType mode, Func<bool>? canDispatch)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<RsrStateCommandType, object>("RotationSolverReborn.ChangeOperatingMode");
            if (canDispatch?.Invoke() == false) return false;
            subscriber.InvokeAction(mode);
            log.Debug($"RSR mode set via IPC: {mode}");
            return true;
        }
        catch (Exception ex)
        {
            log.Debug($"RSR mode IPC unavailable for {mode}: {ex.Message}");
            return false;
        }
    }

    public bool TrySetRsrHostileType(RsrTargetHostileType hostileType)
    {
        return TrySetRsrSetting("HostileType", hostileType.ToString());
    }

    internal bool TryCaptureDungeonRsrAggro(out DungeonRsrLiveOwnership? ownership)
        => TryCaptureRsrAggro(RsrTargetHostileType.AllTargetsCanAttack, out ownership);

    internal bool TryCaptureRsrAggro(RsrTargetHostileType target, out DungeonRsrLiveOwnership? ownership)
    {
        ownership = null;
        if (!TryReadLiveRsrTargeting(out var current, out var detail))
        {
            LastStatus = detail;
            return false;
        }
        if (current!.ExternalHostile is { } external && external != (byte)target)
        {
            LastStatus = "DAD dungeon RSR targeting retained: an active external targeting override has priority.";
            return false;
        }
        ownership = new DungeonRsrLiveOwnership(current);
        LastStatus = "DAD dungeon RSR targeting ownership accepted; application waits for eligible combat.";
        return true;
    }

    internal bool ApplyDungeonRsrAggro(DungeonRsrLiveOwnership ownership)
    {
        var applied = ApplyOwnedRsrAggro(ownership, RsrTargetHostileType.AllTargetsCanAttack);
        if (applied)
            LastStatus = "DAD dungeon All Attackable Targets confirmed without changing operating mode.";
        return applied;
    }

    internal bool TryObserveRsrAggroOwner(DungeonRsrLiveOwnership ownership, out bool matches)
    {
        var readable = TryReadLiveRsrTargeting(out var current, out var detail);
        matches = readable && ownership.MatchesIdentity(current!);
        if (!readable) LastStatus = detail;
        return readable;
    }

    internal bool ApplyOwnedRsrAggro(DungeonRsrLiveOwnership ownership, RsrTargetHostileType target)
    {
        if (!TryReadLiveRsrTargeting(out var current, out var detail) || !ownership.MatchesIdentity(current!))
        {
            LastStatus = string.IsNullOrEmpty(detail)
                ? "DAD dungeon RSR targeting retained: the provider, configuration or job changed."
                : detail;
            return false;
        }
        var all = (byte)target;
        if (current!.ExternalHostile is { } external && external != all)
        {
            LastStatus = "DAD dungeon RSR targeting retained: an active external targeting override has priority.";
            return false;
        }
        if (current.ConfiguredHostile != (ownership.ExpectedConfiguredHostile ?? ownership.OriginalConfiguredHostile))
        {
            LastStatus = "DAD dungeon RSR targeting retained: a newer configured targeting change is present.";
            return false;
        }
        if (current.ConfiguredHostile != all)
        {
            _ = TrySetRsrHostileType(target);
        }
        var readable = TryReadLiveRsrTargeting(out var after, out detail) && ownership.MatchesIdentity(after!);
        if (readable && after!.ConfiguredHostile == all && current.ConfiguredHostile != all)
            ownership.ExpectedConfiguredHostile = all;
        if (!readable || after!.ConfiguredHostile != all || after.EffectiveHostile != all)
        {
            LastStatus = string.IsNullOrEmpty(detail)
                ? "DAD dungeon RSR targeting write was not confirmed in configured and effective readback."
                : detail;
            return false;
        }
        LastStatus = $"RSR {target} confirmed without changing operating mode.";
        return true;
    }

    internal bool StopOwnedRsrAggro(DungeonRsrLiveOwnership ownership, RsrTargetHostileType savedTarget,
        out bool targetConfirmed)
    {
        targetConfirmed = false;
        if (!TryReadLiveRsrTargeting(out var current, out var detail) || !ownership.MatchesIdentity(current!))
        {
            LastStatus = string.IsNullOrEmpty(detail) ? "RSR targeting stop retained after a native identity change." : detail;
            return false;
        }
        if (current!.ConfiguredHostile != (ownership.ExpectedConfiguredHostile ?? ownership.OriginalConfiguredHostile)
            || current.ExternalHostile is { } external && external != (byte)savedTarget)
        {
            LastStatus = "RSR questing targeting released; newer native targeting is retained.";
            return true;
        }
        targetConfirmed = ApplyOwnedRsrAggro(ownership, savedTarget);
        return targetConfirmed;
    }

    internal bool ReleaseDungeonRsrAggro(DungeonRsrLiveOwnership ownership, bool preserveNewerSelection = false)
        => ReleaseOwnedRsrAggro(ownership, preserveNewerSelection);

    internal bool ReleaseOwnedRsrAggro(DungeonRsrLiveOwnership ownership, bool preserveNewerSelection = false)
    {
        if (preserveNewerSelection || ownership.ExpectedConfiguredHostile is null)
        {
            LastStatus = preserveNewerSelection
                ? "DAD dungeon RSR targeting released; the newer intentional selection is retained."
                : "DAD dungeon RSR targeting released without a live targeting write.";
            return true;
        }
        if (!TryReadLiveRsrTargeting(out var current, out var detail) || !ownership.MatchesIdentity(current!))
        {
            LastStatus = string.IsNullOrEmpty(detail)
                ? "DAD dungeon RSR targeting restoration is unavailable after a provider, configuration or job change."
                : detail;
            return false;
        }
        if (current!.ConfiguredHostile != ownership.ExpectedConfiguredHostile)
        {
            LastStatus = "DAD dungeon RSR targeting released; the newer live targeting value is retained.";
            return true;
        }
        _ = TrySetRsrHostileType((RsrTargetHostileType)ownership.OriginalConfiguredHostile);
        if (!TryReadLiveRsrTargeting(out var restored, out detail) || !ownership.MatchesIdentity(restored!)
            || restored!.ConfiguredHostile != ownership.OriginalConfiguredHostile
            || restored.EffectiveHostile != (restored.ExternalHostile ?? ownership.OriginalConfiguredHostile))
        {
            LastStatus = string.IsNullOrEmpty(detail)
                ? "DAD dungeon RSR targeting restoration was not confirmed."
                : detail;
            return false;
        }
        LastStatus = "DAD dungeon RSR configured targeting restored; active external overrides are retained.";
        return true;
    }

    private bool TryReadLiveRsrTargeting(out RsrLiveTargetingSnapshot? snapshot, out string detail)
    {
        snapshot = null;
        try
        {
            var loaded = pluginInterface.InstalledPlugins.Where(plugin => plugin.IsLoaded
                && plugin.InternalName == "RotationSolver").ToArray();
            if (loaded.Length != 1)
            {
                detail = "DAD dungeon RSR targeting is unavailable: exactly one loaded RotationSolver provider is required.";
                return false;
            }
            var instance = BossModExternalAutomationSnapshotProvider.FindLivePluginInstance(loaded[0], out var assembly, out detail);
            if (instance is null || assembly is null || assembly.GetName().Name != "RotationSolver"
                || instance.GetType().FullName != "RotationSolver.RotationSolverPlugin")
            {
                detail = "DAD dungeon RSR targeting is unavailable: the live provider identity is unsupported.";
                return false;
            }
            return TryReadRsrTargeting(instance, assembly, out snapshot, out detail);
        }
        catch (Exception ex)
        {
            detail = $"DAD dungeon RSR targeting read is unavailable: {ex.GetBaseException().Message}";
            return false;
        }
    }

    internal static bool TryReadRsrTargeting(object provider, Assembly basic,
        out RsrLiveTargetingSnapshot? snapshot, out string detail)
    {
        snapshot = null;
        detail = "DAD dungeon RSR targeting is unavailable: the verified live member contract is unsupported.";
        try
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public;
            var service = basic.GetType("RotationSolver.Basic.Service");
            var data = basic.GetType("RotationSolver.Basic.DataCenter");
            var configs = basic.GetType("RotationSolver.Basic.Configuration.Configs");
            var hostileType = basic.GetType("RotationSolver.Basic.Data.TargetHostileType");
            var overrideType = basic.GetType("RotationSolver.Basic.Data.IpcStateOverrides");
            var configProperty = service?.GetProperty("Config", flags);
            var jobProperty = data?.GetProperty("Job", flags);
            var activeProperty = data?.GetProperty("ActiveIpcOverrides", flags);
            var effectiveProperty = data?.GetProperty("CurrentTargetToHostileType", flags);
            if (configs is null || hostileType is not { IsEnum: true } || Enum.GetUnderlyingType(hostileType) != typeof(byte)
                || overrideType is null || configProperty?.PropertyType != configs
                || jobProperty?.PropertyType.FullName != "ECommons.ExcelServices.Job" || !jobProperty.PropertyType.IsEnum
                || jobProperty.PropertyType.Assembly.GetName().Name != "ECommons"
                || activeProperty?.PropertyType != overrideType || effectiveProperty?.PropertyType != hostileType
                || configProperty.GetValue(null) is not { } config || config.GetType() != configs)
                return false;
            var configuredProperty = configs.GetProperty("HostileType", BindingFlags.Instance | BindingFlags.Public);
            var externalProperty = overrideType.GetProperty("HostileType", BindingFlags.Instance | BindingFlags.Public);
            if (configuredProperty?.PropertyType != hostileType
                || externalProperty?.PropertyType != typeof(Nullable<>).MakeGenericType(hostileType))
                return false;
            var job = Convert.ToUInt32(jobProperty.GetValue(null), CultureInfo.InvariantCulture);
            if (job == 0)
                return false;
            foreach (var expected in Enum.GetValues<RsrTargetHostileType>())
                if (!Enum.TryParse(hostileType, expected.ToString(), out var nativeValue)
                    || Convert.ToByte(nativeValue, CultureInfo.InvariantCulture) != (byte)expected)
                    return false;
            var configured = configuredProperty.GetValue(config);
            var effective = effectiveProperty.GetValue(null);
            var active = activeProperty.GetValue(null);
            if (active is not null && active.GetType() != overrideType)
                return false;
            var external = active is null ? null : externalProperty.GetValue(active);
            if (configured is null || effective is null || !Enum.IsDefined(hostileType, configured)
                || !Enum.IsDefined(hostileType, effective) || external is not null && !Enum.IsDefined(hostileType, external))
                return false;
            var configuredValue = Convert.ToByte(configured, CultureInfo.InvariantCulture);
            var effectiveValue = Convert.ToByte(effective, CultureInfo.InvariantCulture);
            var externalValue = external is null ? (byte?)null : Convert.ToByte(external, CultureInfo.InvariantCulture);
            if (!Enum.IsDefined(typeof(RsrTargetHostileType), configuredValue)
                || effectiveValue != (externalValue ?? configuredValue)
                || !ReferenceEquals(config, configProperty.GetValue(null))
                || job != Convert.ToUInt32(jobProperty.GetValue(null), CultureInfo.InvariantCulture))
                return false;
            snapshot = new RsrLiveTargetingSnapshot(provider, config, basic.FullName!, job,
                configuredValue, externalValue, effectiveValue);
            detail = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            detail = $"DAD dungeon RSR targeting read is unavailable: {ex.GetBaseException().Message}";
            return false;
        }
    }

    public bool TrySetRsrSupportTargeting(bool enabled)
    {
        return TrySetRsrSetting("FriendlyPartyNpcHealRaise3", enabled ? "true" : "false");
    }

    public bool TrySetRsrPoslockCasting(bool enabled)
    {
        return TrySetRsrSetting("PoslockCasting", enabled ? "true" : "false");
    }

    public bool TryGetWrathAutoRotationState(out bool enabled)
    {
        enabled = false;

        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState");
            enabled = subscriber.InvokeFunc();
            log.Debug($"Wrath auto-rotation state read via IPC: {enabled}");
            return true;
        }
        catch (Exception ex)
        {
            log.Debug($"Wrath auto-rotation state IPC unavailable: {ex.Message}");
            return false;
        }
    }

    public bool TryGetDaedalusEnabled(out bool enabled)
    {
        enabled = false;

        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<bool>(DaedalusIsEnabledChannel);
            enabled = subscriber.InvokeFunc();
            log.Debug($"Daedalus enabled state read via IPC: {enabled}");
            return true;
        }
        catch (Exception ex)
        {
            log.Debug($"Daedalus enabled-state IPC unavailable: {ex.Message}");
            return false;
        }
    }

    public bool TrySetDaedalusEnabled(bool enabled)
        => TrySetDaedalusEnabled(enabled, null);

    internal bool TrySetDaedalusEnabled(bool enabled, Func<bool>? canDispatch)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<bool, object>(DaedalusSetEnabledChannel);
            if (canDispatch?.Invoke() == false) return false;
            subscriber.InvokeAction(enabled);
            log.Debug($"Daedalus enabled state set via IPC: {enabled}");
            return true;
        }
        catch (Exception ex)
        {
            log.Debug($"Daedalus SetEnabled IPC unavailable for {enabled}: {ex.Message}");
            return false;
        }
    }

    private bool TrySetRsrSetting(string settingName, string value)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<RsrOtherCommandType, string, object>("RotationSolverReborn.OtherCommand");
            subscriber.InvokeAction(RsrOtherCommandType.Settings, $"{settingName} {value}");
            log.Debug($"RSR setting applied via IPC: {settingName}={value}");
            return true;
        }
        catch (Exception ex)
        {
            log.Debug($"RSR setting IPC unavailable for {settingName}={value}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Set Automaton (CBT) tweak state via IPC.
    /// </summary>
    public bool SetAutomatonTweakState(string tweak, bool enabled)
    {
        try
        {
            // Use simple action call for Automaton IPC - no return value needed
            TryIpcAction<string, bool>("Automaton.SetTweakState", tweak, enabled);
            log.Information($"[IPC] Set Automaton tweak {tweak}={enabled}");
            return true;
        }
        catch (Exception ex)
        {
            log.Error($"[IPC] Failed to set Automaton tweak {tweak}={enabled}: {ex.Message}");
            return false;
        }
    }

    private IReadOnlyList<AutorotPreset> LoadPresetFiles()
    {
        var presetDir = GetPresetDirectory();
        if (!Directory.Exists(presetDir))
        {
            log.Warning($"BossMod preset directory not found: {presetDir}");
            return Array.Empty<AutorotPreset>();
        }

        var presets = new List<AutorotPreset>(PresetFileNames.Length);
        foreach (var fileName in PresetFileNames)
        {
            var path = Path.Combine(presetDir, fileName);
            if (!File.Exists(path))
            {
                log.Warning($"Packaged BossMod preset missing: {path}");
                continue;
            }

            try
            {
                var json = File.ReadAllText(path);
                var name = ReadPresetName(json);
                if (string.IsNullOrWhiteSpace(name))
                {
                    log.Warning($"Packaged BossMod preset has no Name property: {path}");
                    continue;
                }

                presets.Add(new AutorotPreset(name, json));
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"Failed to read packaged BossMod preset: {path}");
            }
        }

        return presets;
    }

    private string GetPresetDirectory()
    {
        var assemblyDir = Path.GetDirectoryName(pluginInterface.AssemblyLocation.FullName);
        if (!string.IsNullOrWhiteSpace(assemblyDir))
            return Path.Combine(assemblyDir, "data", "bm");

        return Path.Combine(AppContext.BaseDirectory, "data", "bm");
    }

    private static string? ReadPresetName(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("Name", out var nameElement)
            ? nameElement.GetString()
            : null;
    }

    private bool TryCreatePreset(string name, string json, out bool usedLegacy)
    {
        usedLegacy = false;
        // Native overwrite updates the active preset reference too. Deleting first would
        // discard the existing definition and selection when creation is rejected.
        var result = TryBoolIpc("BossMod.Presets.Create", json, true);
        if (result.HasValue)
        {
            if (result.Value)
            {
                log.Information($"Preset '{name}' created via BossMod-compatible IPC");

                return IsExactRuntimePreset(name);
            }

            log.Warning($"BossMod.Presets.Create returned false for preset '{name}'");
            return false;
        }

        var legacyResult = TryStringIpc("BossMod.Presets.Create", json);
        if (legacyResult != null)
        {
            usedLegacy = legacyResult.Length == 0;
            LogLegacyPresetResult("BossMod.Presets.Create", name, legacyResult);
            return legacyResult.Length == 0 && IsExactRuntimePreset(name);
        }

        legacyResult = TryStringIpc("BossModReborn.Presets.Create", json);
        if (legacyResult != null)
        {
            usedLegacy = legacyResult.Length == 0;
            LogLegacyPresetResult("BossModReborn.Presets.Create", name, legacyResult);
            return legacyResult.Length == 0 && IsExactRuntimePreset(name);
        }

        return false;
    }

    private bool? TryBoolIpc(string channel)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<bool>(channel);
            return subscriber.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Debug($"IPC {channel} not available: {ex.Message}");
            return null;
        }
    }

    private bool? TryBoolIpc<TArg>(string channel, TArg arg)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<TArg, bool>(channel);
            return subscriber.InvokeFunc(arg);
        }
        catch (Exception ex)
        {
            log.Debug($"IPC {channel} not available: {ex.Message}");
            return null;
        }
    }

    private bool? TryBoolIpc<TArg1, TArg2>(string channel, TArg1 arg1, TArg2 arg2)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<TArg1, TArg2, bool>(channel);
            return subscriber.InvokeFunc(arg1, arg2);
        }
        catch (Exception ex)
        {
            log.Debug($"IPC {channel} not available: {ex.Message}");
            return null;
        }
    }

    private string? TryStringIpc<TArg>(string channel, TArg arg)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<TArg, string>(channel);
            return subscriber.InvokeFunc(arg);
        }
        catch (Exception ex)
        {
            log.Debug($"IPC {channel} not available: {ex.Message}");
            return null;
        }
    }

    private string? TryStringIpc(string channel)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<string>(channel);
            return subscriber.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Debug($"IPC {channel} not available: {ex.Message}");
            return null;
        }
    }

    private void TryIpcAction(string channel)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<object?>(channel);
            subscriber.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Debug($"IPC {channel} not available: {ex.Message}");
        }
    }

    private void TryIpcAction<TArg>(string channel, TArg arg)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<TArg, object?>(channel);
            subscriber.InvokeFunc(arg);
        }
        catch (Exception ex)
        {
            log.Debug($"IPC {channel} not available: {ex.Message}");
        }
    }

    private void TryIpcAction<TArg1, TArg2>(string channel, TArg1 arg1, TArg2 arg2)
    {
        try
        {
            var subscriber = pluginInterface.GetIpcSubscriber<TArg1, TArg2, object?>(channel);
            subscriber.InvokeFunc(arg1, arg2);
        }
        catch (Exception ex)
        {
            log.Debug($"IPC {channel} not available: {ex.Message}");
        }
    }

    private void LogLegacyPresetResult(string channel, string presetName, string result)
    {
        if (result.Length == 0)
            log.Information($"Preset '{presetName}' handled via legacy IPC channel {channel}");
        else
            log.Warning($"Legacy IPC {channel} returned '{result}' for preset '{presetName}'");
    }

    public void Dispose()
    {
        ReleaseOwnedBossModSettings(ownedSettings is not null
            && ownedIdentity.Config.CleanupMode == FrenRiderCleanupMode.TurnEverythingOff);
    }

    private sealed record AutorotPreset(string Name, string Json);
}

public sealed record BossModPresetCatalog(string Provider, bool Readable,
    IReadOnlyList<string> DisplayedNames, IReadOnlyList<string> DefinitionNames,
    IReadOnlyList<string> NativeNames, string Detail)
{
    internal static BossModPresetCatalog Unavailable(string provider, string detail)
        => new(provider, false, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), detail);
}

internal sealed record BossModRuntimePresetState(bool ForceDisabled, IReadOnlyList<string> Names)
{
    internal static bool Matches(BossModRuntimePresetState? first, BossModRuntimePresetState? second)
        => first is not null && second is not null && first.ForceDisabled == second.ForceDisabled
            && first.Names.SequenceEqual(second.Names, StringComparer.Ordinal);
}

internal sealed record RsrLiveTargetingSnapshot(object Provider, object Config, string BasicAssemblyIdentity,
    uint Job, byte ConfiguredHostile, byte? ExternalHostile, byte EffectiveHostile);

internal sealed class DungeonRsrLiveOwnership(RsrLiveTargetingSnapshot original)
{
    private readonly WeakReference<object> provider = new(original.Provider);
    private readonly WeakReference<object> config = new(original.Config);
    private readonly uint job = original.Job;
    private readonly string basicAssemblyIdentity = original.BasicAssemblyIdentity;
    internal byte OriginalConfiguredHostile { get; } = original.ConfiguredHostile;
    internal byte? ExpectedConfiguredHostile { get; set; }
    internal bool MatchesIdentity(RsrLiveTargetingSnapshot current)
        => current is not null && current.Job == job && current.BasicAssemblyIdentity == basicAssemblyIdentity
            && provider.TryGetTarget(out var capturedProvider) && ReferenceEquals(capturedProvider, current.Provider)
            && config.TryGetTarget(out var capturedConfig) && ReferenceEquals(capturedConfig, current.Config);
}

internal sealed record BossModSettingsSnapshot(BossModRuntimePresetState? Runtime,
    bool StoredSelectorReadable, string? StoredAiSelector, double? PreferredDistance, bool? AiEnabled,
    bool? ManualTarget = null)
{
    internal static BossModSettingsSnapshot Unavailable { get; } = new(null, false, null, null, null);
}

internal sealed class BossModSettingsOwnership(string provider, BossModSettingsSnapshot original)
{
    internal BossModSettingsSnapshot Original { get; } = original;
    internal BossModRuntimePresetState? OwnedRuntime { get; private set; }
    internal WeakReference<object>? TargetFilterPreset { get; set; }
    internal string? OwnedStoredSelector { get; private set; }
    internal double? OwnedDistance { get; private set; }
    internal bool? OwnedManualTarget { get; private set; }
    internal bool TargetFilterManualTargetChanged { get; set; }
    internal bool TargetFilterEngagementChecked { get; set; }
    private (WeakReference<object> Config, string Member, string Original)? targetFilterEngagement;
    private bool? ownedAiEnabled;

    internal void ApplyTargetFilterEngagement(object config, string member)
    {
        if (!BossModExternalAutomationSnapshotProvider.TryGetInstanceMember(config, member, out var value)
            || value is not Enum original || original.ToString() == "Engaged"
            || !Enum.TryParse(original.GetType(), "Engaged", out var engaged))
            return;

        targetFilterEngagement = (new(config), member, original.ToString());
        if (!WriteEngagement(config, member, (Enum)engaged!))
            targetFilterEngagement = null;
    }

    internal bool RestoreTargetFilterEngagement()
    {
        if (targetFilterEngagement is { } change && change.Config.TryGetTarget(out var config))
        {
            if (!BossModExternalAutomationSnapshotProvider.TryGetInstanceMember(config, change.Member, out var current))
                return false;
            if (current is Enum engaged && engaged.ToString() == "Engaged"
                && (!Enum.TryParse(engaged.GetType(), change.Original, out var original)
                    || !WriteEngagement(config, change.Member, (Enum)original!)))
                return false;
        }

        targetFilterEngagement = null;
        TargetFilterEngagementChecked = false;
        return true;
    }

    private static bool WriteEngagement(object config, string member, Enum value)
    {
        var type = config.GetType();
        if (type.GetProperty(member) is { CanWrite: true } property && property.PropertyType == value.GetType())
            property.SetValue(config, value);
        else if (type.GetField(member) is { IsInitOnly: false } field && field.FieldType == value.GetType())
            field.SetValue(config, value);
        else
            return false;

        return BossModExternalAutomationSnapshotProvider.TryGetInstanceMember(config, member, out var current)
            && Equals(current, value);
    }

    internal bool CanChangeRuntime(BossModSettingsSnapshot current)
        => current.Runtime is not null
            && (OwnedRuntime is null ? BossModRuntimePresetState.Matches(current.Runtime, Original.Runtime)
                : MatchesOwnedRuntime(current));
    internal bool CanChangeDistance(double? current)
        => Original.PreferredDistance is { } originalDistance && double.IsFinite(originalDistance)
            && current == (OwnedDistance ?? originalDistance);
    internal bool CanChangeManualTarget(bool? current)
        => Original.ManualTarget is { } originalManualTarget
            && current == (OwnedManualTarget ?? originalManualTarget);
    internal bool? GetManualTargetCleanupTarget(bool? current)
        => OwnedManualTarget is { } owned && current == owned ? Original.ManualTarget : null;
    internal bool CanChangeAi(BossModSettingsSnapshot current)
        => current.AiEnabled is not null && current.AiEnabled == (ownedAiEnabled ?? Original.AiEnabled);
    internal bool OwnsEnabledAiPreset(string name) => ownedAiEnabled == true && OwnedStoredSelector == name;
    internal void OwnRuntime(BossModRuntimePresetState state) => OwnedRuntime = state;
    internal void OwnStoredSelector(string? selector) => OwnedStoredSelector = selector;
    internal void OwnDistance(double distance) => OwnedDistance = distance;
    internal void OwnManualTarget(bool manualTarget) => OwnedManualTarget = manualTarget;
    internal void ReleaseManualTarget() => OwnedManualTarget = null;
    internal bool MatchesOwnedRuntime(BossModSettingsSnapshot current)
    {
        if (BossModRuntimePresetState.Matches(current.Runtime, OwnedRuntime))
            return true;
        return OwnedRuntime is { } owned && MatchesKnownAiRuntimeEffect(owned, current);
    }
    internal BossModRuntimePresetState? GetRuntimeCleanupTarget(BossModSettingsSnapshot current, bool turnEverythingOff)
        => current.Runtime is null ? null : turnEverythingOff
            ? new BossModRuntimePresetState(true, Array.Empty<string>())
            : MatchesOwnedRuntime(current) ? Original.Runtime : current.Runtime;
    internal bool MatchesKnownAiRuntimeEffect(BossModRuntimePresetState previous, BossModSettingsSnapshot current)
    {
        if (ownedAiEnabled is null || current.AiEnabled != ownedAiEnabled || previous.ForceDisabled
            || current.Runtime is not { ForceDisabled: false } runtime)
            return false;
        if (AutorotIpcService.IsNativeBossModProvider(provider))
            return ownedAiEnabled == true && OwnedStoredSelector is { } selector
                && current.StoredSelectorReadable && current.StoredAiSelector == selector
                && runtime.Names.Count == 1 && runtime.Names[0] == selector;
        // VBM rebuilds only its hidden Multibox entry, appending it when AI is on.
        // The order and exact names of every other active preset must still match.
        var names = previous.Names.Where(name => name != "VBM Multibox");
        return runtime.Names.SequenceEqual(ownedAiEnabled == true ? names.Append("VBM Multibox") : names, StringComparer.Ordinal);
    }
    internal static bool IsAiCommandRuntimeEffect(string provider, BossModSettingsSnapshot before,
        BossModSettingsSnapshot after, bool enabled)
    {
        if (after.AiEnabled != enabled || after.Runtime is null || before.Runtime is null)
            return false;
        if (BossModRuntimePresetState.Matches(before.Runtime, after.Runtime))
            return true;
        if (provider == "VBM" && !before.Runtime.ForceDisabled && !after.Runtime.ForceDisabled)
        {
            var names = before.Runtime.Names.Where(name => name != "VBM Multibox");
            return after.Runtime.Names.SequenceEqual(enabled ? names.Append("VBM Multibox") : names, StringComparer.Ordinal);
        }
        return AutorotIpcService.IsNativeBossModProvider(provider) && after.Runtime is { ForceDisabled: false, Names.Count: 0 };
    }
    internal void ObserveAiCommand(BossModSettingsSnapshot before, BossModSettingsSnapshot after, bool enabled)
    {
        var matched = CanChangeRuntime(before);
        if (after.AiEnabled == enabled)
            ownedAiEnabled = enabled;
        if (!matched || !IsAiCommandRuntimeEffect(provider, before, after, enabled))
            return;
        OwnedRuntime = after.Runtime;
    }
}
