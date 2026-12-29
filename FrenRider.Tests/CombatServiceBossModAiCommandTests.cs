using FrenRider.Services;
using FrenRider.Models;
using System.Reflection;
using System.Reflection.Emit;

namespace FrenRider.Tests;

public sealed class CombatServiceBossModAiCommandTests
{
    [Theory]
    [InlineData("/rotation cancel", null, "/rotation", false)]
    [InlineData("/rotation cancel", "RotationSolver", null, false)]
    [InlineData("/rotation cancel", "RotationSolver", "/rotation", true)]
    [InlineData("/rotation auto", "Automaton", "/rotation", false)]
    [InlineData("/cbt", null, "/cbt", false)]
    [InlineData("/cbt disable AutoFollow", "Automaton", null, false)]
    [InlineData("/cbt disable AutoFollow", "Automaton", "/cbt", true)]
    [InlineData("/cbt enable AutoFollow", "RotationSolver", "/cbt", false)]
    [InlineData("/bmrai off", null, null, true)]
    public void OptionalChatCommandsRequireTheirLoadedPluginAndRegisteredCommand(
        string command, string? loadedPlugin, string? registeredCommand, bool expected)
        => Assert.Equal(expected, GameHelpers.CanDispatchChatCommand(command,
            name => name == loadedPlugin, name => name == registeredCommand));

    [Theory]
    [InlineData(true, "VBM", true, false, false, true)]
    [InlineData(true, "BMR", true, false, false, false)]
    [InlineData(true, "GodMod", true, false, false, false)]
    [InlineData(true, "RSR", true, false, false, false)]
    [InlineData(false, "VBM", true, false, false, false)]
    [InlineData(true, "VBM", false, false, false, false)]
    [InlineData(true, "VBM", true, true, false, false)]
    [InlineData(true, "VBM", true, false, true, false)]
    public void QuestingVbmHoldAppliesOnlyToEnabledIdleOverworldVbm(bool enabled, string provider,
        bool active, bool duty, bool combat, bool held)
        => Assert.Equal(held, CombatService.ShouldHoldQuestingVbm(enabled, provider, active, duty, combat));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void QuestingTargetPolicyPreservesSavedProfileAndOperatingMode(int mode)
    {
        var profile = new CharacterConfig { RotationType = mode, RsrAggroType = 3 };
        Assert.Equal(1, CombatService.ResolveQuestingRsrAggro(profile, true, false));
        Assert.Equal(0, CombatService.ResolveQuestingRsrAggro(profile, true, true));
        Assert.Equal(mode == 4 ? 1 : 3, CombatService.ResolveQuestingRsrAggro(profile, false, true));
        Assert.Equal(mode, profile.RotationType);
        Assert.Equal(3, profile.RsrAggroType);
    }

    [Theory]
    [InlineData(ZoneType.Overworld, false, false, "general")]
    [InlineData(ZoneType.Overworld, true, false, "fate")]
    [InlineData(ZoneType.Overworld, true, true, "general")]
    [InlineData(ZoneType.DeepDungeon, false, false, "deep dungeon")]
    [InlineData(ZoneType.DeepDungeon, true, false, "fate")]
    [InlineData(ZoneType.DeepDungeon, true, true, "deep dungeon")]
    public void IgnoreFatesUsesOrdinaryZonePresetWithoutChangingSavedChoices(
        ZoneType zone, bool inFate, bool ignoreFates, string expected)
    {
        var config = new CharacterConfig
        {
            AutoRotationType = "general",
            AutoRotationTypeDD = "deep dungeon",
            AutoRotationTypeFATE = "fate",
            IgnoreFates = ignoreFates,
            AutoSyncFate = true,
        };

        Assert.Equal(expected, CombatService.SelectManualPresetForZone(config, zone, inFate));
        Assert.Equal("general", config.AutoRotationType);
        Assert.Equal("deep dungeon", config.AutoRotationTypeDD);
        Assert.Equal("fate", config.AutoRotationTypeFATE);
        Assert.True(config.AutoSyncFate);
    }

    [Fact]
    public void BossModAiOffTurnsBothImplementationsOff()
    {
        Assert.Equal(
            new[] { "/bmrai off", "/vbmai off" },
            CombatService.BuildBossModAiCommands(1, "BMR"));
    }

    [Theory]
    [InlineData(true, true, true, 142u, 81u, true)]
    [InlineData(false, true, true, 142u, 81u, false)]
    [InlineData(true, false, true, 142u, 81u, false)]
    [InlineData(true, true, false, 142u, 81u, false)]
    [InlineData(true, true, true, 142u, 82u, false)]
    [InlineData(true, true, true, 143u, 81u, false)]
    public void DragonNeckAiHoldRequiresExactNativeDutyAndCombat(bool enabled, bool inDuty,
        bool inCombat, uint territory, uint cfc, bool held)
        => Assert.Equal(held, CombatService.ShouldHoldDragonNeckBossModAi(enabled, inDuty, inCombat, territory, cfc));

    [Theory]
    [InlineData("BMR")]
    [InlineData("GodMod")]
    [InlineData("VBM")]
    [InlineData("RSR")]
    [InlineData("WRATH")]
    [InlineData("DAEDALUS")]
    public void DragonNeckCombatSuppressesAiRefreshAndRestoresConfiguredProviderAfterCombat(string provider)
    {
        var profile = new CharacterConfig { Enabled = true, BossModAI = 0, RotationPlugin = 2, RotationType = 0 };
        var before = CombatService.BuildBossModAiCommands(profile.BossModAI, provider);
        var held = CombatService.ShouldHoldDragonNeckBossModAi(profile.Enabled, true, true, 142, 81);
        Assert.Equal(new[] { "/bmrai off", "/vbmai off" },
            CombatService.BuildBossModAiCommands(profile.BossModAI, provider, dragonNeckCombat: held));
        Assert.Equal(new[] { "/bmrai off", "/vbmai off" },
            CombatService.BuildBossModAiCommands(profile.BossModAI, provider,
                interactionVbmPauseActive: true, dragonNeckCombat: held));
        held = CombatService.ShouldHoldDragonNeckBossModAi(profile.Enabled, true, false, 142, 81);
        Assert.Equal(before, CombatService.BuildBossModAiCommands(profile.BossModAI, provider, dragonNeckCombat: held));
        Assert.Equal(0, profile.BossModAI);
        Assert.Equal(2, profile.RotationPlugin);
        Assert.Equal(0, profile.RotationType);
    }

    [Fact]
    public void DragonNeckDeparturePreservesExplicitAiOffChoice()
    {
        var profile = new CharacterConfig { Enabled = true, BossModAI = 1 };
        var held = CombatService.ShouldHoldDragonNeckBossModAi(profile.Enabled, true, true, 142, 81);
        Assert.Equal(new[] { "/bmrai off", "/vbmai off" },
            CombatService.BuildBossModAiCommands(profile.BossModAI, "RSR", dragonNeckCombat: held));
        held = CombatService.ShouldHoldDragonNeckBossModAi(profile.Enabled, false, false, 0, 0);
        Assert.Equal(new[] { "/bmrai off", "/vbmai off" },
            CombatService.BuildBossModAiCommands(profile.BossModAI, "RSR", dragonNeckCombat: held));
        Assert.Equal(1, profile.BossModAI);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void DragonNeckSkipsAbsentAiProvidersWithoutChangingOrdinaryOffCommands(bool bmr, bool vbm)
    {
        bool Registered(string command) => command == "/bmrai" ? bmr : command == "/vbmai" && vbm;
        var expected = new List<string>();
        if (bmr) expected.Add("/bmrai off");
        if (vbm) expected.Add("/vbmai off");
        Assert.Equal(expected, CombatService.BuildBossModAiCommands(0, "RSR",
            dragonNeckCombat: true, commandRegistered: Registered));
        Assert.Equal(new[] { "/bmrai off", "/vbmai off" },
            CombatService.BuildBossModAiCommands(1, "RSR", commandRegistered: Registered));
    }

    [Theory]
    [InlineData(0, "BMR", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData(0, "GodMod", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData(99, "RSR", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData(0, "WRATH", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData(0, "DAEDALUS", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData(0, "VBM", new[] { "/vbmai on" })]
    public void BossModAiOnUsesSelectedImplementation(int bossModAI, string pluginName, string[] commands)
    {
        Assert.Equal(
            commands,
            CombatService.BuildBossModAiCommands(bossModAI, pluginName));
    }

    [Theory]
    [InlineData("VBM", new string[] { })]
    [InlineData("BMR", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData("GodMod", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData("RSR", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData("WRATH", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    [InlineData("DAEDALUS", new[] { "/bmrai forbidactions off", "/bmrai on" })]
    public void AdsInteractionPauseDefersOnlyVbmOn(string provider, string[] expected)
        => Assert.Equal(expected, CombatService.BuildBossModAiCommands(0, provider,
            interactionVbmPauseActive: true));

    [Theory]
    [InlineData("VBM")]
    [InlineData("BMR")]
    [InlineData("GodMod")]
    public void AdsInteractionPausePreservesExplicitAiOff(string provider)
        => Assert.Equal(new[] { "/bmrai off", "/vbmai off" },
            CombatService.BuildBossModAiCommands(1, provider, interactionVbmPauseActive: true));

    [Theory]
    [InlineData("BMR", "FRENRIDER - TANK", "/bmrai setpresetname FRENRIDER - TANK")]
    [InlineData("GodMod", "FRENRIDER - TANK", "/bmrai setpresetname FRENRIDER - TANK")]
    [InlineData("RSR", "passive - ranged", "/bmrai setpresetname passive - ranged")]
    [InlineData("WRATH", "passive - melee", "/bmrai setpresetname passive - melee")]
    [InlineData("DAEDALUS", "passive - tank", "/bmrai setpresetname passive - tank")]
    [InlineData("VBM", "FRENRIDER - RANGED", "/vbm ar set FRENRIDER - RANGED")]
    public void PresetPushTargetsOnlySelectedBossModProvider(
        string pluginName,
        string presetName,
        string expectedCommand)
    {
        Assert.Equal(
            new[] { expectedCommand },
            CombatService.BuildBossModPresetCommands(pluginName, presetName));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("none")]
    [InlineData("NONE")]
    public void PresetPushSkipsDisabledPresetNames(string presetName)
    {
        Assert.Empty(CombatService.BuildBossModPresetCommands("VBM", presetName));
        Assert.Empty(CombatService.BuildBossModPresetCommands("DAEDALUS", presetName));
    }

    [Theory]
    [InlineData(0, "BMR")]
    [InlineData(1, "VBM")]
    [InlineData(2, "RSR")]
    [InlineData(3, "WRATH")]
    [InlineData(4, "DAEDALUS")]
    [InlineData(5, "GodMod")]
    [InlineData(-1, "GodMod")]
    [InlineData(6, "GodMod")]
    public void RotationPluginIndexesRemainCompatible(int pluginIndex, string pluginName)
    {
        Assert.Equal(pluginName, CombatService.ResolveRotationPluginName(pluginIndex));
    }

    [Fact]
    public void DaedalusUsesReviewedTypedIpcChannels()
    {
        Assert.Equal("Daedalus.IsEnabled", AutorotIpcService.DaedalusIsEnabledChannel);
        Assert.Equal("Daedalus.SetEnabled", AutorotIpcService.DaedalusSetEnabledChannel);
    }

    [Fact]
    public void QuestionableSoloInitialShutdownStopsEveryCombatEngine()
    {
        Assert.Equal(
            new[] { "/bmrai off", "/vbmai off", "/rotation cancel", "/wrath auto off" },
            CombatService.BuildQuestionableDutyCombatOffCommands());
    }

    [Fact]
    public void QuestionableSoloInitialShutdownOmitsRsrFallbackWhenIpcHandledIt()
    {
        Assert.Equal(
            new[] { "/bmrai off", "/vbmai off", "/wrath auto off" },
            CombatService.BuildQuestionableDutyCombatOffCommands(includeRsrFallback: false));
    }

    [Fact]
    public void AdsHyperFocusStopsOtherProvidersAndFallsBackToRsrManual()
    {
        Assert.Equal(
            new[] { "/bmrai off", "/vbmai off", "/wrath auto off", "/rotation manual" },
            CombatService.BuildAdsHyperFocusCombatCommands());
    }

    [Fact]
    public void AdsHyperFocusOmitsRsrFallbackWhenTypedIpcHandledManualMode()
    {
        Assert.Equal(
            new[] { "/bmrai off", "/vbmai off", "/wrath auto off" },
            CombatService.BuildAdsHyperFocusCombatCommands(includeRsrFallback: false));
    }

    [Fact]
    public void AdsOwnedDungeonBootstrapUsesConfiguredRsrAutoMode()
    {
        Assert.Equal(
            AutorotIpcService.RsrStateCommandType.Auto,
            CombatService.ResolveRsrStateCommandType(rotationType: 0));
    }

    [Theory]
    [InlineData(ZoneType.Duty, 0, 2, 2, false)]
    [InlineData(ZoneType.Duty, 1, 2, 2, false)]
    [InlineData(ZoneType.Duty, 2, 0, 2, true)]
    [InlineData(ZoneType.Duty, 3, 2, 2, false)]
    [InlineData(ZoneType.Duty, 4, 2, 2, false)]
    [InlineData(ZoneType.Duty, 2, 0, 0, false)]
    [InlineData(ZoneType.Duty, 2, 0, 1, false)]
    [InlineData(ZoneType.Duty, 2, 0, 3, false)]
    [InlineData(ZoneType.Duty, 2, 0, 4, false)]
    [InlineData(ZoneType.Foray, 2, 0, 2, false)]
    [InlineData(ZoneType.Foray, 2, 1, 2, false)]
    [InlineData(ZoneType.Foray, 0, 2, 2, true)]
    public void RsrNoneDisablesOnlyTheEffectiveRsrProvider(ZoneType zone, int provider, int forayProvider,
        int rotationType, bool disabled)
    {
        var config = new CharacterConfig
        {
            Enabled = true, RotationPlugin = provider, RotationPluginForay = forayProvider, RotationType = rotationType,
        };
        var zones = new ZoneService();
        typeof(ZoneService).GetProperty(nameof(ZoneService.CurrentZone))!.SetValue(zones, zone);
        var combat = new CombatService(null!, null!, zones, null!);
        var guard = typeof(CombatService).GetMethod("IsRotationDisabled", BindingFlags.Instance | BindingFlags.NonPublic)!;

        Assert.Equal(disabled, guard.Invoke(combat, [config]));
        Assert.Equal(rotationType, config.RotationType);
    }

    [Theory]
    [InlineData("BMR")]
    [InlineData("VBM")]
    [InlineData("RSR")]
    [InlineData("WRATH")]
    [InlineData("DAEDALUS")]
    public void ManualBossModChoicesApplyToEveryRotationProviderWithoutTheLegacyForceFlag(string provider)
    {
        var config = new CharacterConfig
        {
            ConfigureRotationPresetManually = true,
            ForceBossModPresetRegardlessOfRotation = false,
            AutoRotationType = "null | exact name",
            AutoRotationTypeDD = "Deep Dungeon",
            AutoRotationTypeFATE = "FATE",
        };
        Assert.Equal("null | exact name", CombatService.SelectBossModPresetForProvider(config, provider, ZoneType.Overworld, false, "TANK"));
        Assert.Equal("Deep Dungeon", CombatService.SelectBossModPresetForProvider(config, provider, ZoneType.DeepDungeon, false, "TANK"));
        Assert.Equal("FATE", CombatService.SelectBossModPresetForProvider(config, provider, ZoneType.DeepDungeon, true, "TANK"));
        Assert.False(config.ForceBossModPresetRegardlessOfRotation);
    }

    [Fact]
    public void CatalogUsesAllNativeDefinitionsInOrderAndFiltersOnlyNativeUnavailableChoices()
    {
        var defaults = new[] { new NativePreset("Movement", true), new NativePreset("VBM Multibox", true), new NativePreset("none") };
        var users = new[] { new NativePreset("null"), new NativePreset(" Exact literal name ") };
        var all = defaults.Concat(users).ToArray();
        var bmr = AutorotIpcService.ReadPresetCatalog("BMR", all, defaults, users);
        var vbm = AutorotIpcService.ReadPresetCatalog("VBM", all, defaults, users);
        Assert.True(bmr.Readable);
        Assert.Equal(new[] { "Movement", "VBM Multibox", "null", " Exact literal name " }, bmr.DisplayedNames);
        Assert.Equal(new[] { "null", " Exact literal name " }, vbm.DisplayedNames);
        Assert.Equal("Movement", AutorotIpcService.ResolvePresetSelection("Movement", vbm));
        Assert.Equal("null", AutorotIpcService.ResolvePresetSelection("Deleted preset", vbm));
    }

    [Fact]
    public void NativeLookupCollisionsKeepOnlyTheExactlyReachableName()
    {
        var definitions = new[] { new NativePreset("Alpha"), new NativePreset("alpha"), new NativePreset(" Alpha "), new NativePreset("Beta") };
        var catalog = AutorotIpcService.ReadPresetCatalog("BMR", definitions, definitions, Array.Empty<NativePreset>());
        Assert.Equal(new[] { "Alpha", "Beta" }, catalog.DisplayedNames);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("none")]
    [InlineData("NONE")]
    public void ExplicitNoneIsPreservedEvenWhenNativeEntriesExist(string choice)
    {
        var presets = new[] { new NativePreset("First") };
        var catalog = AutorotIpcService.ReadPresetCatalog("BMR", presets, presets, Array.Empty<NativePreset>());
        Assert.Equal(choice, AutorotIpcService.ResolvePresetSelection(choice, catalog));
    }

    [Fact]
    public void UnreadableAndEmptyCatalogsDoNotProveDeletion()
    {
        var unavailable = AutorotIpcService.ReadPresetCatalog("BMR", new[] { new object() }, Array.Empty<object>(), Array.Empty<object>());
        var empty = AutorotIpcService.ReadPresetCatalog("VBM", Array.Empty<object>(), Array.Empty<object>(), Array.Empty<object>());
        Assert.False(unavailable.Readable);
        Assert.True(empty.Readable);
        Assert.Equal("Saved", AutorotIpcService.ResolvePresetSelection("Saved", unavailable));
        Assert.Equal("Saved", AutorotIpcService.ResolvePresetSelection("Saved", empty));
    }

    [Fact]
    public void MissingActiveSelectorReplacementPreservesDormantProfileFields()
    {
        var config = new CharacterConfig { AutoRotationType = "General", AutoRotationTypeDD = "Deleted", AutoRotationTypeFATE = "FATE" };
        var presets = new[] { new NativePreset("First") };
        var catalog = AutorotIpcService.ReadPresetCatalog("VBM", presets, presets, Array.Empty<NativePreset>());
        var selector = CombatService.GetManualPresetSelector(config, ZoneType.DeepDungeon, false);
        CombatService.WriteManualPresetSelector(config, selector, AutorotIpcService.ResolvePresetSelection(CombatService.ReadManualPresetSelector(config, selector), catalog));
        Assert.Equal("General", config.AutoRotationType);
        Assert.Equal("First", config.AutoRotationTypeDD);
        Assert.Equal("FATE", config.AutoRotationTypeFATE);
    }

    [Fact]
    public void LiveCatalogRoutesUseTheExistingProviderAndNeverStartAHostedService()
    {
        var first = new object();
        var second = new object();
        Assert.Same(first, AutorotIpcService.ReadRotationDatabase("BMR", new NativePlugin(first), typeof(NativePlugin).Assembly));
        Assert.Same(second, AutorotIpcService.ReadRotationDatabase("BMR", new NativePlugin(second), typeof(NativePlugin).Assembly));

        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FrenRiderCatalogRouteTest"), AssemblyBuilderAccess.Run);
        var typeBuilder = assembly.DefineDynamicModule("NativeTypes").DefineType("BossMod.Services.TickService", TypeAttributes.Public);
        typeBuilder.DefineField("_rotationDB", typeof(object), FieldAttributes.Public);
        var tickType = typeBuilder.CreateType()!;
        var tick = Activator.CreateInstance(tickType)!;
        tickType.GetField("_rotationDB")!.SetValue(tick, first);
        var services = new NativeServices(tick);
        var hosted = new NativeHostedPlugin(new NativeHost(services));
        Assert.Same(first, AutorotIpcService.ReadRotationDatabase("VBM", hosted, assembly));
        Assert.Equal(tickType, services.RequestedType);
        services.Service = new object();
        Assert.Null(AutorotIpcService.ReadRotationDatabase("VBM", hosted, assembly));
        Assert.Null(AutorotIpcService.ReadRotationDatabase("VBM", hosted, typeof(NativeHostedPlugin).Assembly));
    }

    [Fact]
    public void SettingsOnlyChangesDoNotRequireEngineActivation()
    {
        var profile = new CharacterConfig();
        var before = new CombatSettingsSnapshot(profile, "RSR", "passive - ranged", 0, 0, 1, 3, DaedalusTargetMode.None);
        Assert.False(CombatService.RequiresCombatActivation(before, before with { RsrAggroType = 0 }));
        Assert.False(CombatService.RequiresCombatActivation(before, before with { Preset = "Custom" }));
        Assert.False(CombatService.RequiresCombatActivation(before, before with { Positional = 1 }));
        Assert.False(CombatService.RequiresCombatActivation(before, before with { BossModAI = 1 }));
        Assert.False(CombatService.RequiresCombatActivation(before, before));
        Assert.True(CombatService.RequiresCombatActivation(before, before with { Profile = new CharacterConfig() }));
        Assert.True(CombatService.RequiresCombatActivation(before, before with { Provider = "VBM" }));
        Assert.True(CombatService.RequiresCombatActivation(before, before with { RotationType = 1 }));
    }

    [Fact]
    public void NewVbmCatalogUsesItsRegisteredDatabaseAndRejectsAnotherRuntimeType()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("SyntheticVbmCatalog"), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("Provider");
        module.DefineType("BossMod.Services.TickService", TypeAttributes.Public).CreateType();
        var databaseType = module.DefineType("BossMod.Autorotation.RotationDatabase", TypeAttributes.Public).CreateType()!;
        var database = Activator.CreateInstance(databaseType)!;
        var services = new NativeServices(database);
        var provider = new NativeHostedPlugin(new NativeHost(services));

        Assert.Same(database, AutorotIpcService.ReadRotationDatabase("VBM", provider, assembly));
        Assert.Equal(databaseType, services.RequestedType);
        services.Service = new object();
        Assert.Null(AutorotIpcService.ReadRotationDatabase("VBM", provider, assembly));
    }

    private sealed record NativePreset(string Name, bool HiddenByDefault = false);
    private sealed record NativePlugin(object _rotationDB);
    private sealed record NativeHost(IServiceProvider Services);
    private sealed record NativeHostedPlugin(NativeHost Host);
    private sealed class NativeServices(object service) : IServiceProvider
    {
        internal object Service = service;
        internal Type? RequestedType;
        public object? GetService(Type serviceType) { RequestedType = serviceType; return Service; }
    }
}
