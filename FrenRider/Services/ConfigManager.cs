using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FrenRider.Models;

namespace FrenRider.Services;

public class ConfigManager : IDadProfileStore
{
    private const string CollectorAccountIdPrefix = "collector-";
    private const string CollectorAccountAlias = "Collector Account";

    private readonly IPluginLog log;
    private readonly string configDir;

    private readonly Dictionary<string, AccountConfig> accounts = new();
    private readonly TemporaryProfileOverlay temporaryProfileOverlay = new();

    public string CurrentAccountId { get; set; } = "";
    public string ActiveCharacterKey { get; private set; } = "";

    // Event to notify when FrenRider enabled state changes
    public event Action<bool>? OnFrenRiderEnabledChanged;
    internal event Action? OnEffectiveProfileChanging;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private sealed record ConfigCopySetting(string Label, Action<CharacterConfig, CharacterConfig> Copy);

    private sealed record ConfigCopyTab(string Name, string[] Aliases, ConfigCopySetting[] Settings);

    private static readonly ConfigCopyTab[] DefaultSyncTabs =
    {
        new(
            "Profile",
            new[] { "Profile", "Party" },
            new[]
            {
                Setting("Fren Rider enabled by default", (source, target) => target.Enabled = source.Enabled),
                Setting("Activation mode", (source, target) => target.ActivationMode = source.ActivationMode),
                Setting("Fren Name", (source, target) => target.FrenName = source.FrenName),
                Setting("DAD Profile Acceptance", (source, target) => target.ProfileAcceptancePolicy = source.ProfileAcceptancePolicy),
                Setting("Fly You Fools", (source, target) => target.FlyYouFools = source.FlyYouFools),
                Setting("Try Teleport to Fren When Out of Zone", (source, target) => target.TryTeleportToFrenWhenOutOfZone = source.TryTeleportToFrenWhenOutOfZone),
                Setting("Follow local aetheryte networks", (source, target) => target.FollowLocalAetheryteNetworks = source.FollowLocalAetheryteNetworks),
                Setting("Teleport Delay", (source, target) => target.TeleportToFrenDelaySeconds = source.TeleportToFrenDelaySeconds),
                Setting("Nudge in duty when fren not nearby/in-zone", (source, target) => target.NudgeInDutyWhenFrenNotNearbyOrInZone = source.NudgeInDutyWhenFrenNotNearbyOrInZone),
                Setting("Mount-up to chase fren", CopyMountUpToChaseFren),
                Setting("Mount Name", (source, target) => target.FoolFlier = source.FoolFlier),
                Setting("Update Interval", (source, target) => target.UpdateInterval = source.UpdateInterval),
                Setting("Auto Discard", (source, target) => target.EnableAutoDiscard = source.EnableAutoDiscard),
            }),
        new(
            "Recovery",
            new[] { "Recovery" },
            new[]
            {
                Setting("Respawn after death outside duties", CopyRespawnOutsideDuties),
                Setting("Respawn after death inside duties", CopyRespawnInsideDuties),
                Setting("Use Phoenix Downs for recovery", (source, target) => target.UsePhoenixDownsForRecovery = source.UsePhoenixDownsForRecovery),
                Setting("Revive anyone within range outdoors", (source, target) => target.ReviveAnyoneOutdoors = source.ReviveAnyoneOutdoors),
                Setting("Allow Phoenix Down use during combat", (source, target) => target.AllowPhoenixDownInCombat = source.AllowPhoenixDownInCombat),
                Setting("Full stickiness", (source, target) => target.PhoenixFullStickiness = source.PhoenixFullStickiness),
                Setting("Phoenix Down recovery limits", (source, target) =>
                {
                    target.PhoenixRecoveryLimit = source.PhoenixRecoveryLimit;
                    target.PhoenixRecoverySeconds = source.PhoenixRecoverySeconds;
                    target.PhoenixRecoveryStartedCasts = source.PhoenixRecoveryStartedCasts;
                }),
                Setting("No Phoenix Down available", (source, target) => target.PhoenixGiveUpWithoutItem = source.PhoenixGiveUpWithoutItem),
                Setting("Corpse is unreachable", (source, target) => target.PhoenixGiveUpUnreachable = source.PhoenixGiveUpUnreachable),
                Setting("ADS recovery support is unavailable", (source, target) => target.PhoenixGiveUpWithoutAds = source.PhoenixGiveUpWithoutAds),
            }),
        new(
            "Chocobo",
            new[] { "Chocobo" },
            new[]
            {
                Setting("Summon Chocobo", (source, target) => target.ForceGysahl = source.ForceGysahl),
                Setting("Companion Stance", (source, target) => target.CompanionStrat = source.CompanionStrat),
                Setting("Automatically feed Chocobo", (source, target) => target.ChocoboAutoFeed = source.ChocoboAutoFeed),
                Setting("Companion food", (source, target) => target.ChocoboFoodItemId = source.ChocoboFoodItemId),
                Setting("Gysahl Greens stock target", (source, target) => target.ChocoboGreensStockTarget = source.ChocoboGreensStockTarget),
                Setting("Companion food stock target", (source, target) => target.ChocoboFoodStockTarget = source.ChocoboFoodStockTarget),
                Setting("Automatically allocate Chocobo skills", (source, target) => target.ChocoboAutoAllocateSkills = source.ChocoboAutoAllocateSkills),
                Setting("Skill priority", (source, target) => target.ChocoboSkillPriority = source.ChocoboSkillPriority == null ? null : new List<int>(source.ChocoboSkillPriority)),
            }),
        new(
            "Follow",
            new[] { "Follow", "Distance" },
            new[]
            {
                Setting("Cling exclusions", (source, target) => target.ClingExcludedTerritoryIds = new List<uint>(source.ClingExcludedTerritoryIds)),
                Setting("Cling Distance", (source, target) => target.Cling = source.Cling),
                Setting("Cling Type", (source, target) => target.ClingType = source.ClingType),
                Setting("Cling Type (Duty)", (source, target) => target.ClingTypeDuty = source.ClingTypeDuty),
                Setting("Social Distance", (source, target) => target.SocialDistancing = source.SocialDistancing),
                Setting("Social Distance Indoors", (source, target) => target.SocialDistancingIndoors = source.SocialDistancingIndoors),
                Setting("X Wiggle", (source, target) => target.SocialDistanceXWiggle = source.SocialDistanceXWiggle),
                Setting("Z Wiggle", (source, target) => target.SocialDistanceZWiggle = source.SocialDistanceZWiggle),
                Setting("Max Follow Distance", (source, target) => target.MaxBistance = source.MaxBistance),
                Setting("Max Follow Distance (Foray)", (source, target) => target.MaxBistanceForay = source.MaxBistanceForay),
                Setting("DD Extra Distance", (source, target) => target.DDDistance = source.DDDistance),
                Setting("FATE Extra Distance", (source, target) => target.FDistance = source.FDistance),
                Setting("Auto Sync FATE", (source, target) => target.AutoSyncFate = source.AutoSyncFate),
                Setting("Pause cling for FATE", (source, target) => target.PauseClingForFate = source.PauseClingForFate),
                Setting("Ignore FATEs", (source, target) => target.IgnoreFates = source.IgnoreFates),
                Setting("Formation Following", (source, target) => target.Formation = source.Formation),
                Setting("Follow in Combat", (source, target) => target.FollowInCombat = source.FollowInCombat),
                Setting("Harmonized Cling Reset Ticks", (source, target) => target.HClingReset = source.HClingReset),
            }),
        new(
            "Combat",
            new[] { "Combat" },
            new[]
            {
                Setting("Configure rotation preset manually", (source, target) => target.ConfigureRotationPresetManually = source.ConfigureRotationPresetManually),
                Setting("Try to catch beasts", (source, target) => target.TryToCatchBeasts = source.TryToCatchBeasts),
                Setting("Capture HP: more than 5 levels below you", (source, target) => target.CaptureHpFarBelow = source.CaptureHpFarBelow),
                Setting("Capture HP: within 5 levels below you or equal", (source, target) => target.CaptureHpNearOrEqual = source.CaptureHpNearOrEqual),
                Setting("BM Rotation Preset", (source, target) => target.AutoRotationType = source.AutoRotationType),
                Setting("BM Rotation Preset (DD)", (source, target) => target.AutoRotationTypeDD = source.AutoRotationTypeDD),
                Setting("BM Rotation Preset (FATE)", (source, target) => target.AutoRotationTypeFATE = source.AutoRotationTypeFATE),
                Setting("Rotation Plugin", (source, target) => target.RotationPlugin = source.RotationPlugin),
                Setting("Rotation Plugin (Foray)", (source, target) => target.RotationPluginForay = source.RotationPluginForay),
                Setting("Daedalus Engage Mode", (source, target) => target.DaedalusTargetMode = source.DaedalusTargetMode),
                Setting("Force BossMod preset regardless of rotation", (source, target) => target.ForceBossModPresetRegardlessOfRotation = source.ForceBossModPresetRegardlessOfRotation),
                Setting("BossMod AI", (source, target) => target.BossModAI = source.BossModAI),
                Setting("Obstacle maps on", (source, target) => target.ObstacleMapsOn = source.ObstacleMapsOn),
                Setting("Positional", (source, target) => target.PositionalInCombat = source.PositionalInCombat),
                Setting("Max AI Distance", (source, target) => target.MaxAIDistance = source.MaxAIDistance),
                Setting("LB Threshold %", (source, target) => target.LimitPct = source.LimitPct),
                Setting("RSR Operating Mode", (source, target) => target.RotationType = source.RotationType),
                Setting("RSR Aggro Type", (source, target) => target.RsrAggroType = source.RsrAggroType),
                Setting("BMR reduce activation range for outdoor areas", (source, target) => target.BmrReduceActivationRangeForOutdoorAreas = source.BmrReduceActivationRangeForOutdoorAreas),
                Setting("BMR Disable Hunt Modules", (source, target) => target.BmrDisableHuntModules = source.BmrDisableHuntModules),
                Setting("BMR Disable Queen Lunatender", (source, target) => target.BmrDisableQueenLunatender = source.BmrDisableQueenLunatender),
                Setting("Cleanup Mode", (source, target) => target.CleanupMode = source.CleanupMode),
            }),
        new(
            "Limit Break",
            new[] { "Limit Break" },
            new[]
            {
                Setting("Tank Limit Break", (source, target) => target.LimitBreak.Tank = source.LimitBreak.Tank.Clone()),
                Setting("Healer Limit Break", (source, target) => target.LimitBreak.Healer = source.LimitBreak.Healer.Clone()),
                Setting("Melee Limit Break", (source, target) => target.LimitBreak.Melee = source.LimitBreak.Melee.Clone()),
                Setting("Physical ranged Limit Break", (source, target) => target.LimitBreak.PhysicalRanged = source.LimitBreak.PhysicalRanged.Clone()),
                Setting("Magical ranged Limit Break", (source, target) => target.LimitBreak.MagicalRanged = source.LimitBreak.MagicalRanged.Clone()),
            }),
        new(
            "Duty",
            new[] { "Duty", "Ads", "Duty / ADS / Exit" },
            new[]
            {
                Setting("ADS Legacy Handoff", CopyAdsLegacySettings),
                Setting("ADS Solo", CopyAdsDutyFamily(AdsDutyCategory.Solo)),
                Setting("ADS 4-Man", CopyAdsDutyFamily(AdsDutyCategory.FourMan)),
                Setting("ADS 8-Man", CopyAdsDutyFamily(AdsDutyCategory.EightMan)),
                Setting("ADS Alliance", CopyAdsDutyFamily(AdsDutyCategory.Alliance)),
                Setting("ADS Guild Hest", CopyAdsDutyFamily(AdsDutyCategory.GuildHest)),
                Setting("ADS Deep Dungeon", CopyAdsDutyFamily(AdsDutyCategory.DeepDungeon)),
                Setting("ADS Treasure Dungeon", CopyAdsDutyFamily(AdsDutyCategory.TreasureDungeon)),
                Setting("ADS Other", CopyAdsDutyFamily(AdsDutyCategory.Other)),
                Setting("ADS Chest Opening", (source, target) => target.AdsEnableChestOpening = source.AdsEnableChestOpening),
                Setting("ADS Preset Selection", (source, target) => target.AdsPresetSelection = source.AdsPresetSelection),
                Setting("ADS Duty Migration State", (source, target) => target.AdsDutyFamilySettingsMigrated = source.AdsDutyFamilySettingsMigrated),
                Setting("Raid ADS Loot", (source, target) => target.RaidAdsLootEnabled = source.RaidAdsLootEnabled),
                Setting("Raid Accept Rez", (source, target) => target.RaidAcceptRez = source.RaidAcceptRez),
                Setting("Raid Remain Until Manual Exit", (source, target) => target.RaidRemainUntilManualExit = source.RaidRemainUntilManualExit),
                Setting("Raid Loot Appearance Wait", (source, target) => target.RaidLootAppearanceWaitSeconds = source.RaidLootAppearanceWaitSeconds),
                Setting("ADS Exit Method", CopyExitMethod),
                Setting("Invite Whitelist", (source, target) => target.InviteWhitelist = new List<string>(source.InviteWhitelist)),
                Setting("Teleport offers", (source, target) => target.TeleportOfferAutoAccept = source.TeleportOfferAutoAccept),
                Setting("Party invites", (source, target) => target.PartyInviteAutoAccept = source.PartyInviteAutoAccept),
                Setting("Exit Method", CopyExitMethod),
                Setting("Duty-end delay", (source, target) => target.ExitAfterDutySeconds = source.ExitAfterDutySeconds),
            }),
        new(
            "Automation",
            new[] { "Automation", "Misc" },
            new[]
            {
                Setting("Loot Type", (source, target) => target.FulfType = source.FulfType),
                Setting("Food", CopyFood),
                Setting("Use HQ food", (source, target) => target.FeedMeUseHighQuality = source.FeedMeUseHighQuality),
                Setting("Search for Food if Depleted", (source, target) => target.FeedMeSearch = source.FeedMeSearch),
                Setting("XP Item", (source, target) => target.XpItem = source.XpItem),
                Setting("Repair Mode", (source, target) => target.Repair = source.Repair),
                Setting("Repair City", (source, target) => target.RepairCity = source.RepairCity),
                Setting("Repair At % Durability", (source, target) => target.TornClothes = source.TornClothes),
                Setting("Enable Auto Desynth", (source, target) => target.EnableAutoDesynth = source.EnableAutoDesynth),
                Setting("Echo Messages", (source, target) => target.SpamPrinter = source.SpamPrinter),
                Setting("Debug Mode", (source, target) => target.DebugMode = source.DebugMode),
                Setting("Idle Mode", (source, target) => target.IdleActionMode = source.IdleActionMode),
                Setting("Idle Command", (source, target) => target.IdleAction = source.IdleAction),
                Setting("List Source", (source, target) => target.IdleListMode = source.IdleListMode),
                Setting("Custom Idle List", (source, target) => target.CustomIdleList = CharacterConfig.CloneCustomIdleList(source.CustomIdleList)),
                Setting("Idle Ticks Before Action", (source, target) => target.IdleTicksBeforeAction = source.IdleTicksBeforeAction),
                Setting("Auto Discard", (source, target) => target.EnableAutoDiscard = source.EnableAutoDiscard),
                Setting("Equip job stone for current class", (source, target) => target.EquipJobStoneForCurrentClass = source.EquipJobStoneForCurrentClass),
                Setting("Arcanist job preference", (source, target) => target.PreferredArcanistJob = source.PreferredArcanistJob),
                Setting("Push Presets On Enable", (source, target) => target.AutorotPushOnEnable = source.AutorotPushOnEnable),
            }),
    };

    public ConfigManager(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.log = log;
        configDir = pluginInterface.GetPluginConfigDirectory();
        if (!Directory.Exists(configDir))
            Directory.CreateDirectory(configDir);

        LoadAllAccounts();
    }

    internal bool TryReadLauncherAccountId(out string accountId)
    {
        if (TryReadLauncherAccountId(configDir, out accountId, out var error))
            return true;

        log.Warning(error);
        return false;
    }

    internal static bool TryReadLauncherAccountId(
        string configDirectory,
        out string accountId,
        out string error)
    {
        accountId = "";
        error = "";

        var pluginConfigsDirectory = Directory.GetParent(configDirectory);
        var launcherRoot = pluginConfigsDirectory?.Parent;
        if (pluginConfigsDirectory == null
            || !pluginConfigsDirectory.Name.Equals("pluginConfigs", StringComparison.OrdinalIgnoreCase)
            || launcherRoot == null)
        {
            error = $"Cannot resolve XIVLauncher root from plugin config directory {configDirectory}";
            return false;
        }

        var coreLauncherConfigPath = launcherRoot.Name.Equals(".xlcore", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(launcherRoot.FullName, "launcher.ini")
            : Path.Combine(launcherRoot.FullName, ".xlcore", "launcher.ini");
        if (File.Exists(coreLauncherConfigPath))
            return TryReadCoreLauncherAccountId(coreLauncherConfigPath, out accountId, out error);

        var launcherConfigPath = Path.Combine(launcherRoot.FullName, "launcherConfigV3.json");
        try
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(launcherConfigPath),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("CurrentAccountId", out var accountIdElement)
                || accountIdElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(accountIdElement.GetString()))
            {
                error = $"XIVLauncher config {launcherConfigPath} has no usable CurrentAccountId";
                return false;
            }

            accountId = accountIdElement.GetString()!;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to read XIVLauncher account ID from {launcherConfigPath}: {ex.Message}";
            return false;
        }
    }

    private static bool TryReadCoreLauncherAccountId(
        string launcherConfigPath,
        out string accountId,
        out string error)
    {
        accountId = "";
        error = "";

        try
        {
            foreach (var rawLine in File.ReadLines(launcherConfigPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] is '#' or ';' or '[')
                    continue;

                var separatorIndex = line.IndexOf('=');
                if (separatorIndex <= 0
                    || !line[..separatorIndex].Trim().Equals("CurrentAccountId", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = line[(separatorIndex + 1)..].Trim();
                if (value.Length >= 2
                    && ((value[0] == '"' && value[^1] == '"')
                        || (value[0] == '\'' && value[^1] == '\'')))
                {
                    value = value[1..^1].Trim();
                }

                if (!string.IsNullOrWhiteSpace(value))
                {
                    accountId = value;
                    return true;
                }

                break;
            }

            error = $"XIVLauncher.Core config {launcherConfigPath} has no usable CurrentAccountId";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Failed to read XIVLauncher.Core account ID from {launcherConfigPath}: {ex.Message}";
            return false;
        }
    }

    public static bool CanSyncDefaultTab(string tabName)
        => FindTab(tabName) != null;

    private static ConfigCopySetting Setting(string label, Action<CharacterConfig, CharacterConfig> copy)
        => new(label, copy);

    private static void CopyRespawnOutsideDuties(CharacterConfig source, CharacterConfig target)
    {
        target.RespawnOutsideDuties = source.RespawnOutsideDuties;
        target.RespawnOutsideDutiesDelaySeconds = source.RespawnOutsideDutiesDelaySeconds;
    }

    private static void CopyRespawnInsideDuties(CharacterConfig source, CharacterConfig target)
    {
        target.RespawnInsideDuties = source.RespawnInsideDuties;
        target.RespawnInsideDutiesDelaySeconds = source.RespawnInsideDutiesDelaySeconds;
    }

    private static void CopyMountUpToChaseFren(CharacterConfig source, CharacterConfig target)
    {
        target.MountUpToChaseFren = source.MountUpToChaseFren;
        target.MountUpToChaseFrenDistance = source.MountUpToChaseFrenDistance;
        target.MountUpToChaseFrenDelaySeconds = source.MountUpToChaseFrenDelaySeconds;
    }

    private static void CopyAdsLegacySettings(CharacterConfig source, CharacterConfig target)
    {
        target.UseAdsIfAvailable = source.UseAdsIfAvailable;
        target.AdsMaturityThreshold = source.AdsMaturityThreshold;
    }

    private static Action<CharacterConfig, CharacterConfig> CopyAdsDutyFamily(AdsDutyCategory category)
        => (source, target) =>
        {
            var settings = source.GetAdsDutyFamilySettings(category);
            target.EnsureAdsDutyFamilySettingsInitialized();
            target.SetAdsDutyFamilySettings(
                category,
                settings.Enabled,
                settings.MaturityThreshold,
                settings.HandoffDelaySeconds);
        };

    private static void CopyExitMethod(CharacterConfig source, CharacterConfig target)
    {
        target.UseAdsLeaveAfterAdsDuty = source.UseAdsLeaveAfterAdsDuty;
        target.ExitAfterDutyEnds = source.ExitAfterDutyEnds;
        target.LeaveWhenAllLeft = source.LeaveWhenAllLeft;
        target.NormalizeExitMethodSelection();
    }

    private static void CopyFood(CharacterConfig source, CharacterConfig target)
    {
        target.FeedMeItemId = source.FeedMeItemId;
        target.FeedMeItem = source.FeedMeItem;
    }

    private static ConfigCopyTab? FindTab(string tabName)
        => DefaultSyncTabs.FirstOrDefault(tab =>
            tab.Aliases.Any(alias => alias.Equals(tabName, StringComparison.OrdinalIgnoreCase)));

    private static ConfigCopySetting? FindSetting(string label)
        => DefaultSyncTabs
            .SelectMany(tab => tab.Settings)
            .FirstOrDefault(setting => setting.Label.Equals(label, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<ConfigCopySetting> GetUniqueDefaultSyncSettings()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var setting in DefaultSyncTabs.SelectMany(tab => tab.Settings))
        {
            if (seen.Add(setting.Label))
                yield return setting;
        }
    }

    private static bool ApplyTabSettings(CharacterConfig source, CharacterConfig target, string tabName)
    {
        var tab = FindTab(tabName);
        if (tab == null)
            return false;

        foreach (var setting in tab.Settings)
            setting.Copy(source, target);

        return true;
    }

    public IReadOnlyDictionary<string, AccountConfig> Accounts => accounts;

    public AccountConfig? GetCurrentAccount(string? accountId = null)
    {
        accountId ??= CurrentAccountId;
        if (string.IsNullOrEmpty(accountId)) return null;
        return accounts.TryGetValue(accountId, out var acc) ? acc : null;
    }

    public CharacterConfig GetActiveConfig()
    {
        var account = GetCurrentAccount();
        var overlay = temporaryProfileOverlay.Resolve(CurrentAccountId, ActiveCharacterKey);
        if (overlay != null && TryResolveActiveConfig(account, CurrentAccountId, ActiveCharacterKey, out _))
            return overlay;

        return ResolveActiveConfigOrDisabled(account, CurrentAccountId, ActiveCharacterKey);
    }

    internal QuestionableDutySettingsOverride QuestionableDutySettings { get; } = new();

    internal string QuestionableCharacterIdentity
        => Plugin.ClientState.IsLoggedIn && Plugin.PlayerState.ContentId != 0 &&
           TryResolveActiveConfig(GetCurrentAccount(), CurrentAccountId, ActiveCharacterKey, out _)
            ? $"{CurrentAccountId}/{ActiveCharacterKey}/{Plugin.PlayerState.ContentId}"
            : string.Empty;

    internal AdsDutyFamilySettings GetEffectiveAdsDutyFamilySettings(CharacterConfig config, AdsDutyCategory category)
        => IsActiveCharacterConfig(config)
            ? QuestionableDutySettings.Resolve(config, category, QuestionableCharacterIdentity)
            : config.GetAdsDutyFamilySettings(category);

    internal bool IsQuestionableDutyFamilyControlled(CharacterConfig config, AdsDutyCategory category)
        => IsActiveCharacterConfig(config) &&
           QuestionableDutySettings.Controls(category, QuestionableCharacterIdentity);

    internal DutyExitSettings GetEffectiveDutyExitSettings(CharacterConfig config)
        => IsActiveCharacterConfig(config)
            ? QuestionableDutySettings.ResolveExit(config, QuestionableCharacterIdentity)
            : DutyExitSettings.FromConfig(config);

    private bool IsActiveCharacterConfig(CharacterConfig config)
        => ReferenceEquals(config, GetActiveConfig()) ||
           (TryResolveActiveConfig(GetCurrentAccount(), CurrentAccountId, ActiveCharacterKey, out var saved) &&
            ReferenceEquals(config, saved));

    public CharacterConfig GetCurrentCharacterConfig(string charKey, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        return ResolveEditingConfigOrDisabled(account, charKey);
    }

    internal static CharacterConfig ResolveActiveConfigOrDisabled(
        AccountConfig? account,
        string? currentAccountId,
        string? activeCharacterKey)
    {
        return TryResolveActiveConfig(account, currentAccountId, activeCharacterKey, out var activeConfig)
            ? activeConfig!
            : CreateDisabledConfig();
    }

    internal static CharacterConfig ResolveEditingConfigOrDisabled(AccountConfig? account, string? editingCharacterKey)
    {
        if (account == null)
            return CreateDisabledConfig();

        if (string.IsNullOrEmpty(editingCharacterKey))
            return account.DefaultConfig ?? CreateDisabledConfig();

        return account.Characters.TryGetValue(editingCharacterKey, out var characterConfig)
            && characterConfig != null
                ? characterConfig
                : CreateDisabledConfig();
    }

    private static CharacterConfig CreateDisabledConfig()
        => new()
        {
            Enabled = false,
            AutoSyncFate = false,
            AdsEnableChestOpening = false,
            FeedMeSearch = false,
            TeleportOfferAutoAccept = false,
            PartyInviteAutoAccept = false,
            ExitAfterDutyEnds = false,
            AutorotPushOnEnable = false,
        };

    internal bool TryGetActiveConfig(out CharacterConfig? activeConfig)
    {
        activeConfig = GetActiveConfig();
        return TryResolveActiveConfig(GetCurrentAccount(), CurrentAccountId, ActiveCharacterKey, out _);
    }

    internal bool TryGetLocalActiveConfig(out CharacterConfig? activeConfig)
        => TryResolveActiveConfig(GetCurrentAccount(), CurrentAccountId, ActiveCharacterKey, out activeConfig);

    internal (int InDuty, int OutsideDuty) GetGmcAggroModes()
        => TryGetLocalActiveConfig(out var config) && config != null
            ? ((int)config.GmcAggroInDuty, (int)config.GmcAggroOutsideDuty)
            : (-1, -1);

    internal AutomaticTargetFilterSettings GetEffectiveAutomaticTargetFilter(AutomaticTargetFilterSettings globalSettings)
    {
        if (!TryGetLocalActiveConfig(out var localConfig) || localConfig == null)
            return new();

        return localConfig.AutomaticTargetFilterMode switch
        {
            AutomaticTargetFilterMode.Inherit => globalSettings.Normalize(),
            AutomaticTargetFilterMode.Custom => localConfig.AutomaticTargetFilter with { Enabled = true },
            _ => new(),
        };
    }

    internal static bool TryResolveActiveConfig(
        AccountConfig? account,
        string? currentAccountId,
        string? activeCharacterKey,
        out CharacterConfig? activeConfig)
    {
        activeConfig = null;
        if (account == null
            || string.IsNullOrWhiteSpace(currentAccountId)
            || !string.Equals(account.AccountId, currentAccountId, StringComparison.Ordinal)
            || account.Characters == null
            || string.IsNullOrWhiteSpace(activeCharacterKey)
            || !account.Characters.TryGetValue(activeCharacterKey, out var resolvedConfig)
            || resolvedConfig == null)
        {
            return false;
        }

        activeConfig = resolvedConfig;
        return true;
    }

    public void EnsureAccountSelected(
        string? launcherAccountId,
        string? currentCharacterKey,
        string? aliasHint = null)
    {
        NotifyEffectiveProfileChanging();
        ReleaseTemporaryProfileForCharacterTransition();
        ActiveCharacterKey = "";

        if (string.IsNullOrWhiteSpace(currentCharacterKey))
        {
            CurrentAccountId = "";
            log.Warning("Cannot select an active account without the current character key");
            return;
        }

        var characterKey = currentCharacterKey;
        if (!string.IsNullOrWhiteSpace(launcherAccountId))
        {
            var accountId = launcherAccountId;
            log.Information($"EnsureAccountSelected: LauncherAccountId={accountId}, Character={characterKey}");
            if (TrySelectLauncherAccount(
                    accounts,
                    accountId,
                    characterKey,
                    aliasHint,
                    SaveAccount,
                    DeleteReplacedLegacyAccount,
                    out _,
                    out var selectionFailure))
            {
                CurrentAccountId = accountId;
                return;
            }

            log.Warning(selectionFailure);
        }
        else
        {
            log.Warning("Cannot select an active account without XIVLauncher CurrentAccountId; using the collector account");
        }

        if (!TrySelectCollectorAccount(
                accounts,
                characterKey,
                SaveAccount,
                out var collectorAccount,
                out var collectorFailure))
        {
            CurrentAccountId = "";
            log.Warning(collectorFailure);
            return;
        }

        CurrentAccountId = collectorAccount!.AccountId;
        log.Information($"Selected collector account {CurrentAccountId} for unlinked character {characterKey}");
    }

    internal static bool TrySelectLauncherAccount(
        IDictionary<string, AccountConfig> accountConfigs,
        string launcherAccountId,
        string characterKey,
        string? aliasHint,
        Func<string, bool> saveAccount,
        Action<string> deleteReplacedLegacyAccount,
        out AccountConfig? selectedAccount,
        out string failure)
    {
        selectedAccount = null;
        failure = "";

        var legacyAccountConfigs = accountConfigs
            .Where(kvp => !IsCollectorAccountId(kvp.Key))
            .ToList();
        var matchingLegacyAccounts = legacyAccountConfigs
            .Where(kvp => !string.Equals(kvp.Key, launcherAccountId, StringComparison.Ordinal)
                          && kvp.Value.Characters != null
                          && kvp.Value.Characters.TryGetValue(characterKey, out var config)
                          && config != null)
            .ToList();

        if (accountConfigs.TryGetValue(launcherAccountId, out var existingAccount))
        {
            if (existingAccount.Characters == null)
            {
                failure = $"Launcher account {launcherAccountId} has an invalid character collection";
                return false;
            }

            var copiedCharacter = false;
            var needsCharacterMigration = !existingAccount.Characters.TryGetValue(characterKey, out var existingCharacter)
                                          || existingCharacter == null;
            if (needsCharacterMigration && matchingLegacyAccounts.Count > 1)
            {
                failure = $"Cannot safely migrate {characterKey}: multiple legacy account files contain that character";
                return false;
            }

            if (needsCharacterMigration && matchingLegacyAccounts.Count == 1)
            {
                existingAccount.Characters[characterKey] = existingAccount.DefaultConfig.Clone();
                copiedCharacter = true;
            }

            var previousAlias = existingAccount.AccountAlias;
            var changedAlias = !string.IsNullOrWhiteSpace(aliasHint)
                               && string.IsNullOrWhiteSpace(existingAccount.AccountAlias);
            if (changedAlias)
                existingAccount.AccountAlias = aliasHint!;

            if ((copiedCharacter || changedAlias) && !saveAccount(launcherAccountId))
            {
                if (copiedCharacter)
                    existingAccount.Characters.Remove(characterKey);
                if (changedAlias)
                    existingAccount.AccountAlias = previousAlias;
                failure = $"Failed to save launcher account {launcherAccountId}";
                return false;
            }

            selectedAccount = existingAccount;
            return true;
        }

        if (matchingLegacyAccounts.Count > 1)
        {
            failure = $"Cannot safely migrate {characterKey}: multiple legacy account files contain that character";
            return false;
        }

        if (legacyAccountConfigs.Count == 1 && matchingLegacyAccounts.Count == 1)
        {
            var legacyAccount = matchingLegacyAccounts[0];
            var account = legacyAccount.Value;
            var storedAccountId = account.AccountId;
            var storedAlias = account.AccountAlias;

            account.AccountId = launcherAccountId;
            if (!string.IsNullOrWhiteSpace(aliasHint) && string.IsNullOrWhiteSpace(account.AccountAlias))
                account.AccountAlias = aliasHint!;
            accountConfigs[launcherAccountId] = account;

            if (!saveAccount(launcherAccountId))
            {
                accountConfigs.Remove(launcherAccountId);
                account.AccountId = storedAccountId;
                account.AccountAlias = storedAlias;
                failure = $"Failed to save launcher account {launcherAccountId}; legacy account {legacyAccount.Key} was left unchanged";
                return false;
            }

            accountConfigs.Remove(legacyAccount.Key);
            deleteReplacedLegacyAccount(legacyAccount.Key);
            selectedAccount = account;
            return true;
        }

        var newAccount = new AccountConfig
        {
            RotationDefaultsVersion = AccountConfig.CurrentRotationDefaultsVersion,
            AccountId = launcherAccountId,
            AccountAlias = !string.IsNullOrWhiteSpace(aliasHint)
                ? aliasHint
                : $"Account {accountConfigs.Count + 1}",
        };

        if (matchingLegacyAccounts.Count == 1)
            newAccount.Characters[characterKey] = matchingLegacyAccounts[0].Value.Characters[characterKey].Clone();

        accountConfigs[launcherAccountId] = newAccount;
        if (!saveAccount(launcherAccountId))
        {
            accountConfigs.Remove(launcherAccountId);
            failure = $"Failed to save launcher account {launcherAccountId}";
            return false;
        }

        selectedAccount = newAccount;
        return true;
    }

    internal static bool TrySelectCollectorAccount(
        IDictionary<string, AccountConfig> accountConfigs,
        string characterKey,
        Func<string, bool> saveAccount,
        out AccountConfig? selectedAccount,
        out string failure)
    {
        selectedAccount = null;
        failure = "";

        if (string.IsNullOrWhiteSpace(characterKey))
        {
            failure = "Cannot select a collector account without the current character key";
            return false;
        }

        var existingCollectors = accountConfigs
            .Where(kvp => IsCollectorAccountId(kvp.Key))
            .OrderByDescending(kvp => kvp.Value.Characters != null
                                      && kvp.Value.Characters.TryGetValue(characterKey, out var config)
                                      && config != null)
            .ThenBy(kvp => kvp.Key, StringComparer.Ordinal)
            .ToList();

        var createdCollector = existingCollectors.Count == 0;
        string collectorId;
        AccountConfig collector;
        if (createdCollector)
        {
            collectorId = $"{CollectorAccountIdPrefix}{Guid.NewGuid():N}";
            collector = new AccountConfig
            {
                RotationDefaultsVersion = AccountConfig.CurrentRotationDefaultsVersion,
                AccountId = collectorId,
                AccountAlias = CollectorAccountAlias,
            };
        }
        else
        {
            collectorId = existingCollectors[0].Key;
            collector = existingCollectors[0].Value;
        }

        if (collector.Characters == null || collector.DefaultConfig == null)
        {
            failure = $"Collector account {collectorId} has invalid profile data";
            return false;
        }

        var addedCharacter = !collector.Characters.TryGetValue(characterKey, out var existingCharacter)
                             || existingCharacter == null;
        if (addedCharacter)
            collector.Characters[characterKey] = collector.DefaultConfig.Clone();

        if (createdCollector)
            accountConfigs[collectorId] = collector;

        if ((createdCollector || addedCharacter) && !saveAccount(collectorId))
        {
            if (createdCollector)
                accountConfigs.Remove(collectorId);
            else if (addedCharacter)
                collector.Characters.Remove(characterKey);

            failure = $"Failed to save collector account {collectorId}";
            return false;
        }

        selectedAccount = collector;
        return true;
    }

    private static bool IsCollectorAccountId(string accountId)
        => accountId.StartsWith(CollectorAccountIdPrefix, StringComparison.OrdinalIgnoreCase);

    private void DeleteReplacedLegacyAccount(string accountId)
    {
        try
        {
            var file = Path.Combine(configDir, $"{accountId}_FrenRider.json");
            if (File.Exists(file))
                File.Delete(file);
        }
        catch (Exception ex)
        {
            log.Warning($"Failed to delete replaced legacy config file for {accountId}: {ex.Message}");
        }
    }

    public void EnsureCharacterExists(string characterName, string worldName)
    {
        if (string.IsNullOrEmpty(characterName) || string.IsNullOrEmpty(worldName))
            return;

        var charKey = $"{characterName}@{worldName}";
        if (!string.Equals(charKey, ActiveCharacterKey, StringComparison.Ordinal))
            NotifyEffectiveProfileChanging();
        if (string.IsNullOrEmpty(CurrentAccountId))
        {
            ActiveCharacterKey = "";
            log.Warning($"Cannot activate character {charKey} without a launcher-account-selected config");
            return;
        }

        if (!accounts.TryGetValue(CurrentAccountId, out var accountForChar))
        {
            ActiveCharacterKey = "";
            log.Error($"Current account {CurrentAccountId} missing when adding {charKey}");
            return;
        }

        if (!TryEnsureCharacterExists(accountForChar, charKey, out var added))
        {
            ActiveCharacterKey = "";
            log.Error($"Failed to resolve character {charKey} in account {CurrentAccountId}");
            return;
        }

        if (added)
        {
            if (!SaveAccount(CurrentAccountId))
            {
                accountForChar.Characters.Remove(charKey);
                ActiveCharacterKey = "";
                log.Error($"Failed to persist character {charKey} in account {CurrentAccountId}");
                return;
            }

            log.Information($"Added character {charKey} to account {CurrentAccountId}");
        }

        ActiveCharacterKey = charKey;
    }

    internal static bool TryEnsureCharacterExists(AccountConfig? account, string? charKey, out bool added)
    {
        added = false;
        if (account == null
            || account.Characters == null
            || account.DefaultConfig == null
            || string.IsNullOrWhiteSpace(charKey))
        {
            return false;
        }

        if (account.Characters.TryGetValue(charKey, out var existingConfig) && existingConfig != null)
            return true;

        account.Characters[charKey] = account.DefaultConfig.Clone();
        added = true;
        return true;
    }

    public void ClearActiveCharacter()
    {
        if (string.IsNullOrEmpty(ActiveCharacterKey))
            return;

        NotifyEffectiveProfileChanging();
        ReleaseTemporaryProfileForCharacterTransition();
        log.Information($"Cleared active character profile: {ActiveCharacterKey}");
        ActiveCharacterKey = "";
    }

    internal bool TryInstallTemporaryProfile(DadProfileIdentity identity, CharacterConfig config)
    {
        if (!TryGetLocalActiveConfig(out var localConfig) || localConfig == null)
            return false;
        if (temporaryProfileOverlay.IsInstalled && temporaryProfileOverlay.Identity != identity)
            return false;

        config.ProfileAcceptancePolicy = localConfig.ProfileAcceptancePolicy;
        var previousEnabled = GetActiveConfig().Enabled;
        NotifyEffectiveProfileChanging();
        if (!temporaryProfileOverlay.TryInstall(identity, CurrentAccountId, ActiveCharacterKey, config))
            return false;

        NotifyEffectiveEnabledChanged(previousEnabled, config.Enabled, "temporary DAD profile applied");
        return true;
    }

    internal bool TryReleaseTemporaryProfile(DadProfileIdentity identity)
    {
        if (!temporaryProfileOverlay.IsInstalled || temporaryProfileOverlay.Identity != identity)
            return false;
        var previousEnabled = GetActiveConfig().Enabled;
        NotifyEffectiveProfileChanging();
        if (!temporaryProfileOverlay.TryRelease(identity, out _))
            return false;

        NotifyEffectiveEnabledChanged(previousEnabled, GetActiveConfig().Enabled, "temporary DAD profile released");
        return true;
    }

    internal bool HasTemporaryProfile => temporaryProfileOverlay.IsInstalled;

    private void ReleaseTemporaryProfileForCharacterTransition()
    {
        if (!TryGetLocalActiveConfig(out var localConfig) || localConfig == null)
        {
            ReleaseTemporaryProfileOnUnload();
            return;
        }
        if (!temporaryProfileOverlay.TryReleaseForActiveCharacter(
                CurrentAccountId,
                ActiveCharacterKey,
                localConfig,
                out var previousEnabled,
                out var currentEnabled))
            return;

        NotifyEffectiveEnabledChanged(
            previousEnabled,
            currentEnabled,
            "temporary DAD profile released for character transition");
    }

    internal void ReleaseTemporaryProfileOnUnload()
    {
        var identity = temporaryProfileOverlay.Identity;
        if (identity != null)
        {
            NotifyEffectiveProfileChanging();
            temporaryProfileOverlay.TryRelease(identity, out _);
        }
    }

    internal bool TryReplaceActiveProfilePermanently(CharacterConfig incoming)
    {
        var account = GetCurrentAccount();
        if (temporaryProfileOverlay.IsInstalled
            || !TryReplaceActiveProfilePermanently(
                account,
                ActiveCharacterKey,
                incoming,
                () => SaveAccount(CurrentAccountId),
                out var previousEnabled,
                out var currentEnabled,
                NotifyEffectiveProfileChanging))
            return false;

        NotifyEffectiveEnabledChanged(previousEnabled, currentEnabled, "permanent DAD profile applied");
        return true;
    }

    internal static bool TryReplaceActiveProfilePermanently(
        AccountConfig? account,
        string? activeCharacterKey,
        CharacterConfig incoming,
        Func<bool> persist,
        out bool previousEnabled,
        out bool currentEnabled,
        Action? beforeReplace = null)
    {
        previousEnabled = false;
        currentEnabled = false;
        if (account?.Characters == null
            || string.IsNullOrWhiteSpace(activeCharacterKey)
            || !account.Characters.TryGetValue(activeCharacterKey, out var localConfig)
            || localConfig == null)
        {
            return false;
        }

        var replacement = incoming.Clone();
        replacement.ProfileAcceptancePolicy = localConfig.ProfileAcceptancePolicy;
        replacement.AutomaticTargetFilterMode = localConfig.AutomaticTargetFilterMode;
        replacement.AutomaticTargetFilter = localConfig.AutomaticTargetFilter;
        previousEnabled = localConfig.Enabled;
        currentEnabled = replacement.Enabled;
        beforeReplace?.Invoke();
        account.Characters[activeCharacterKey] = replacement;

        var saved = false;
        try
        {
            saved = persist();
        }
        catch
        {
            // Treat persistence exceptions as an atomic rejection and restore the local row.
        }

        if (saved)
            return true;

        account.Characters[activeCharacterKey] = localConfig;
        previousEnabled = false;
        currentEnabled = false;
        return false;
    }

    private void NotifyEffectiveEnabledChanged(bool previousEnabled, bool currentEnabled, string reason)
    {
        if (previousEnabled == currentEnabled)
            return;

        try
        {
            OnFrenRiderEnabledChanged?.Invoke(currentEnabled);
        }
        catch (Exception ex)
        {
            log.Error(ex, $"[ConfigManager] FrenRider lifecycle callback failed after {reason}.");
        }
    }

    private void NotifyEffectiveProfileChanging()
    {
        try { OnEffectiveProfileChanging?.Invoke(); }
        catch (Exception ex) { log.Error(ex, "[ConfigManager] Combat settings cleanup failed before effective profile replacement."); }
    }

    public string CreateNewAccount(string alias)
    {
        log.Warning("Cannot create an account without XIVLauncher CurrentAccountId");
        return "";
    }

    public void SaveCurrentAccount()
    {
        if (!string.IsNullOrEmpty(CurrentAccountId))
            SaveAccount(CurrentAccountId);
    }

    internal void SaveEditingAccount(string accountId)
    {
        if (GetCurrentAccount(accountId) is { } account) SaveAccount(account.AccountId);
    }

    internal void SaveUnlockedBeasts(IReadOnlySet<uint> beastIds)
    {
        if (UpdateUnlockedBeasts(GetCurrentAccount(), ActiveCharacterKey, beastIds))
            SaveCurrentAccount();
    }

    internal static bool UpdateUnlockedBeasts(AccountConfig? account, string characterKey, IReadOnlySet<uint> beastIds)
    {
        if (account == null || string.IsNullOrEmpty(characterKey) || !account.Characters.ContainsKey(characterKey))
            return false;

        if (account.UnlockedBeasts.TryGetValue(characterKey, out var saved) && beastIds.SetEquals(saved))
            return false;

        account.UnlockedBeasts[characterKey] = beastIds.OrderBy(id => id).ToList();
        return true;
    }

    public bool ClearActiveFrenName()
    {
        if (!TryGetActiveConfig(out var activeConfig) || activeConfig == null)
            return false;

        activeConfig.FrenName = string.Empty;
        return SaveAccount(CurrentAccountId);
    }

    /// <summary>
    /// Atomically configures and enables only the active character profile for DAD.
    /// The default profile is never used as a fallback by this operation.
    /// </summary>
    public bool ConfigureAndEnableActiveCharacter(string nameAtWorld)
    {
        if (string.IsNullOrWhiteSpace(CurrentAccountId))
            return false;

        var account = GetCurrentAccount();
        if (account == null
            || string.IsNullOrWhiteSpace(account.AccountId)
            || !string.Equals(account.AccountId, CurrentAccountId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!IsValidExactNameAtWorld(nameAtWorld)) return false;
        var temporary = temporaryProfileOverlay.Resolve(CurrentAccountId, ActiveCharacterKey);
        bool becameEnabled;
        var succeeded = temporary == null
            ? TryConfigureAndEnableActiveCharacter(account, ActiveCharacterKey, nameAtWorld,
                () => SaveAccount(CurrentAccountId), out becameEnabled)
            : TryConfigureAndEnableProfile(temporary, nameAtWorld, () => true, out becameEnabled);

        if (!succeeded)
            return false;

        if (becameEnabled)
        {
            try
            {
                OnFrenRiderEnabledChanged?.Invoke(true);
            }
            catch (Exception ex)
            {
                // The profile is already durably enabled at this point. Do not report a
                // retryable IPC failure after persistence succeeded, because that would
                // violate the endpoint's false-without-mutation contract.
                log.Error(ex, "[ConfigManager] FrenRider enable lifecycle callback failed after DAD configuration was saved.");
            }

            log.Information("[ConfigManager] FrenRider enabled by DAD for the active character profile.");
        }

        return true;
    }

    internal static bool TryConfigureAndEnableActiveCharacter(
        AccountConfig? account,
        string? activeCharacterKey,
        string? nameAtWorld,
        Func<bool> persist,
        out bool becameEnabled)
    {
        becameEnabled = false;

        if (account == null
            || string.IsNullOrWhiteSpace(account.AccountId)
            || account.Characters == null
            || string.IsNullOrWhiteSpace(activeCharacterKey)
            || !account.Characters.TryGetValue(activeCharacterKey, out var activeConfig)
            || activeConfig == null
            || !IsValidExactNameAtWorld(nameAtWorld))
        {
            return false;
        }

        return TryConfigureAndEnableProfile(activeConfig, nameAtWorld!, persist, out becameEnabled);
    }

    private static bool TryConfigureAndEnableProfile(CharacterConfig activeConfig, string exactNameAtWorld,
        Func<bool> persist, out bool becameEnabled)
    {
        becameEnabled = false;
        var previousFrenName = activeConfig.FrenName;
        var wasEnabled = activeConfig.Enabled;
        var previousActivation = activeConfig.ActivationMode;

        if (wasEnabled && previousActivation == FrenRiderActivationMode.DutyOnly
            && string.Equals(previousFrenName, exactNameAtWorld, StringComparison.Ordinal))
            return true;

        activeConfig.FrenName = exactNameAtWorld;
        activeConfig.Enabled = true;
        activeConfig.ActivationMode = FrenRiderActivationMode.DutyOnly;

        var saved = false;
        try
        {
            saved = persist();
        }
        catch
        {
            // Persistence exceptions are an ordinary endpoint rejection. Restore the
            // exact in-memory values so callers can safely retry.
        }

        if (!saved)
        {
            activeConfig.FrenName = previousFrenName;
            activeConfig.Enabled = wasEnabled;
            activeConfig.ActivationMode = previousActivation;
            return false;
        }

        becameEnabled = !wasEnabled;
        return true;
    }

    internal static bool IsValidExactNameAtWorld(string? nameAtWorld)
    {
        if (string.IsNullOrWhiteSpace(nameAtWorld)
            || !string.Equals(nameAtWorld, nameAtWorld.Trim(), StringComparison.Ordinal)
            || nameAtWorld.Any(char.IsControl))
        {
            return false;
        }

        var separator = nameAtWorld.IndexOf('@');
        if (separator <= 0
            || separator != nameAtWorld.LastIndexOf('@')
            || separator >= nameAtWorld.Length - 1)
        {
            return false;
        }

        var characterName = nameAtWorld[..separator];
        var worldName = nameAtWorld[(separator + 1)..];
        return !string.IsNullOrWhiteSpace(characterName)
               && !string.IsNullOrWhiteSpace(worldName)
               && string.Equals(characterName, characterName.Trim(), StringComparison.Ordinal)
               && string.Equals(worldName, worldName.Trim(), StringComparison.Ordinal)
               && !worldName.Any(char.IsWhiteSpace);
    }

    public void SetFrenRiderEnabled(bool enabled)
        => SetFrenRiderEnabledCore(enabled, explicitRequest: true);

    internal void DisableForRecovery()
        => SetFrenRiderEnabledCore(false, explicitRequest: false);

    private void SetFrenRiderEnabledCore(bool enabled, bool explicitRequest)
    {
        if (!TryGetActiveConfig(out var currentConfig) || currentConfig == null)
        {
            if (!enabled)
            {
                OnFrenRiderEnabledChanged?.Invoke(false);
                log.Information("[ConfigManager] FrenRider stop requested without an active character profile.");
            }
            else
                log.Warning($"[ConfigManager] Ignored enabled state change to {enabled}: no active character profile");
            return;
        }

        var wasEnabled = currentConfig.Enabled;
        var changed = wasEnabled != enabled;
        currentConfig.Enabled = enabled;

        // Manual Off also applies to the saved profile beneath a temporary
        // overlay, so releasing that overlay cannot silently restart FrenRider.
        if (!enabled && explicitRequest && TryGetLocalActiveConfig(out var localConfig) && localConfig != null
            && !ReferenceEquals(localConfig, currentConfig) && localConfig.Enabled)
        {
            localConfig.Enabled = false;
            changed = true;
        }

        if (changed)
            SaveCurrentAccount();

        // A repeated Stop must still cancel work queued while already off.
        if (changed || !enabled)
            OnFrenRiderEnabledChanged?.Invoke(enabled);

        if (changed)
            log.Information($"[ConfigManager] FrenRider enabled state changed: {wasEnabled} -> {enabled}");
    }

    public int SetAllFrenRiderEnabled(bool enabled, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account == null) return 0;

        account.DefaultConfig.Enabled = enabled;
        // Apply the lifecycle before syncing the backing profiles, including a live DAD overlay.
        if (ReferenceEquals(account, GetCurrentAccount()) && TryGetActiveConfig(out _))
            SetFrenRiderEnabled(enabled);

        var count = ApplyDefaultSettingToAllCharacters("Fren Rider enabled by default", accountId);
        if (count == 0)
            SaveAccount(account!.AccountId);
        return count;
    }

    public void ResetCharacterToDefault(string charKey, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account == null) return;

        if (string.IsNullOrEmpty(charKey))
        {
            // Reset default config to plugin defaults
            account.DefaultConfig = new CharacterConfig();
        }
        else if (account.Characters.ContainsKey(charKey))
        {
            // Reset character to current default
            if (ReferenceEquals(GetActiveConfig(), account.Characters[charKey]))
                NotifyEffectiveProfileChanging();
            account.Characters[charKey] = account.DefaultConfig.Clone();
        }

        SaveAccount(account!.AccountId);
    }

    public int ApplyDefaultToAllCharacters(string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account == null) return 0;

        var previousEffectiveEnabled = GetActiveConfig().Enabled;
        var count = ApplyDefaultToAllCharacters(account);
        if (count > 0)
        {
            SaveAccount(account!.AccountId);
            NotifyEffectiveEnabledChanged(
                previousEffectiveEnabled,
                GetActiveConfig().Enabled,
                "DEFAULT CONFIG everything sync");
        }

        log.Information($"[ConfigManager] Synced DEFAULT CONFIG to {count} character profiles in account {CurrentAccountId}");
        return count;
    }

    public int ApplyDefaultTabToAllCharacters(string tabName, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account == null) return 0;

        var previousEffectiveEnabled = GetActiveConfig().Enabled;
        var count = ApplyDefaultTabToAllCharacters(account, tabName);
        if (count > 0)
        {
            SaveAccount(account!.AccountId);
            NotifyEffectiveEnabledChanged(
                previousEffectiveEnabled,
                GetActiveConfig().Enabled,
                $"DEFAULT CONFIG tab '{tabName}' sync");
        }

        log.Information($"[ConfigManager] Synced DEFAULT CONFIG tab '{tabName}' to {count} character profiles in account {CurrentAccountId}");
        return count;
    }

    public int ApplyDefaultSettingToAllCharacters(string label, string? accountId = null)
    {
        var setting = FindSetting(label);
        if (setting == null)
        {
            log.Warning($"[ConfigManager] No DEFAULT CONFIG sync mapping found for setting '{label}'");
            return 0;
        }

        return ApplyDefaultSettingToAllCharacters(label, setting.Copy, accountId);
    }

    public int ApplyDefaultSettingToAllCharacters(string label, Action<CharacterConfig, CharacterConfig> copy, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account == null) return 0;

        var previousEffectiveEnabled = GetActiveConfig().Enabled;
        var count = ApplyDefaultSettingToAllCharacters(account, copy);
        if (count > 0)
        {
            SaveAccount(account!.AccountId);
            NotifyEffectiveEnabledChanged(
                previousEffectiveEnabled,
                GetActiveConfig().Enabled,
                $"DEFAULT CONFIG setting '{label}' sync");
        }

        log.Information($"[ConfigManager] Synced DEFAULT CONFIG setting '{label}' to {count} character profiles in account {CurrentAccountId}");
        return count;
    }

    internal static int ApplyDefaultToAllCharacters(AccountConfig account)
    {
        foreach (var target in account.Characters.Values)
        {
            foreach (var setting in GetUniqueDefaultSyncSettings())
                setting.Copy(account.DefaultConfig, target);
        }

        return account.Characters.Count;
    }

    internal static int ApplyDefaultTabToAllCharacters(AccountConfig account, string tabName)
    {
        var tab = FindTab(tabName);
        if (tab == null)
            return 0;

        foreach (var target in account.Characters.Values)
        {
            foreach (var setting in tab.Settings)
                setting.Copy(account.DefaultConfig, target);
        }

        return account.Characters.Count;
    }

    internal static int ApplyDefaultSettingToAllCharacters(
        AccountConfig account,
        string label)
    {
        var setting = FindSetting(label);
        return setting == null
            ? 0
            : ApplyDefaultSettingToAllCharacters(account, setting.Copy);
    }

    internal static int ApplyDefaultSettingToAllCharacters(
        AccountConfig account,
        Action<CharacterConfig, CharacterConfig> copy)
    {
        ArgumentNullException.ThrowIfNull(copy);

        foreach (var target in account.Characters.Values)
            copy(account.DefaultConfig, target);

        return account.Characters.Count;
    }

    public void ResetCharacterTabToDefault(string charKey, string tabName, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account == null) return;

        var target = string.IsNullOrEmpty(charKey) ? account.DefaultConfig : null;
        if (target == null && account.Characters.TryGetValue(charKey!, out var cc))
            target = cc;
        if (target == null) return;

        var source = string.IsNullOrEmpty(charKey) ? new CharacterConfig() : account.DefaultConfig;
        if (!ApplyTabSettings(source, target, tabName))
            return;

        SaveAccount(account!.AccountId);
    }

    public bool DeleteCharacter(string charKey, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (!TryDeleteCharacter(account, ReferenceEquals(account, GetCurrentAccount()) ? ActiveCharacterKey : "", charKey))
        {
            if (string.Equals(ActiveCharacterKey, charKey, StringComparison.Ordinal))
                log.Warning($"Cannot delete active character config: {charKey}");
            return false;
        }

        SaveAccount(account!.AccountId);
        log.Information($"Deleted character config: {charKey}");
        return true;
    }

    internal static bool TryDeleteCharacter(AccountConfig? account, string? activeCharacterKey, string? charKey)
    {
        if (account == null
            || account.Characters == null
            || string.IsNullOrEmpty(charKey)
            || string.Equals(activeCharacterKey, charKey, StringComparison.Ordinal))
        {
            return false;
        }

        return account.Characters.Remove(charKey);
    }

    internal bool TryResolveOrCreateRemoteProfile(
        string ownerId,
        string islandId,
        string characterId,
        string displayLabel,
        out RemoteProfileRow? row,
        out string code)
    {
        var account = GetCurrentAccount();
        if (!TryResolveOrCreateRemoteProfile(
                account,
                ownerId,
                islandId,
                characterId,
                displayLabel,
                out row,
                out var added,
                out code))
        {
            return false;
        }

        if (!added)
            return true;

        if (SaveAccount(CurrentAccountId))
            return true;

        var addedRowId = row!.RowId;
        account!.RemoteProfiles.RemoveAll(candidate =>
            string.Equals(candidate.RowId, addedRowId, StringComparison.Ordinal));
        row = null;
        code = "save-failed";
        return false;
    }

    internal static bool TryResolveOrCreateRemoteProfile(
        AccountConfig? account,
        string ownerId,
        string islandId,
        string characterId,
        string displayLabel,
        out RemoteProfileRow? row,
        out bool added,
        out string code)
    {
        row = null;
        added = false;
        code = "invalid-local-account";
        if (account?.DefaultConfig == null || account.RemoteProfiles == null)
            return false;

        var matches = account.RemoteProfiles
            .Where(candidate => candidate != null
                                && string.Equals(candidate.OwnerId, ownerId, StringComparison.Ordinal)
                                && string.Equals(candidate.IslandId, islandId, StringComparison.Ordinal)
                                && string.Equals(candidate.CharacterId, characterId, StringComparison.Ordinal))
            .ToList();

        if (matches.Count > 1)
        {
            code = "duplicate-remote-profile";
            return false;
        }

        if (matches.Count == 1)
        {
            row = matches[0];
            code = "ok";
            return true;
        }

        row = new RemoteProfileRow
        {
            RowId = Guid.NewGuid().ToString("N"),
            OwnerId = ownerId,
            IslandId = islandId,
            CharacterId = characterId,
            DisplayLabel = displayLabel,
            Config = account.DefaultConfig.Clone(),
        };
        account.RemoteProfiles.Add(row);
        added = true;
        code = "ok";
        return true;
    }

    public IEnumerable<RemoteProfileRow> GetSortedRemoteProfiles(string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        return account?.RemoteProfiles?
                   .Where(row => row != null)
                   .OrderBy(row => row.DisplayLabel, StringComparer.OrdinalIgnoreCase)
                   .ThenBy(row => row.RowId, StringComparer.Ordinal)
               ?? Enumerable.Empty<RemoteProfileRow>();
    }

    public RemoteProfileRow? GetRemoteProfile(string rowId, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account?.RemoteProfiles == null || string.IsNullOrWhiteSpace(rowId))
            return null;

        var matches = account.RemoteProfiles
            .Where(row => row != null && string.Equals(row.RowId, rowId, StringComparison.Ordinal))
            .Take(2)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    public bool DeleteRemoteProfile(string rowId, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        var row = GetRemoteProfile(rowId, accountId);
        if (account?.RemoteProfiles == null || row == null)
            return false;

        if (!account.RemoteProfiles.Remove(row))
            return false;

        if (SaveAccount(account!.AccountId))
            return true;

        account.RemoteProfiles.Add(row);
        return false;
    }

    public IEnumerable<string> GetSortedCharacterKeys(string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account == null) return Enumerable.Empty<string>();
        return account.Characters.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
    }

    public void UpdateAccountAlias(string alias, string? accountId = null)
    {
        var account = GetCurrentAccount(accountId);
        if (account == null) return;
        account.AccountAlias = alias;
        SaveAccount(account!.AccountId);
    }

    private void LoadAllAccounts()
    {
        try
        {
            var files = Directory.GetFiles(configDir, "*_FrenRider.json");
            foreach (var file in files)
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var account = JsonSerializer.Deserialize<AccountConfig>(json, JsonOptions);
                    if (account != null && !string.IsNullOrEmpty(account.AccountId))
                    {
                        account.DefaultConfig ??= new CharacterConfig();
                        account.Characters ??= new Dictionary<string, CharacterConfig>();
                        account.UnlockedBeasts ??= new Dictionary<string, List<uint>>();
                        account.RemoteProfiles ??= new List<RemoteProfileRow>();
                        accounts[account.AccountId] = account;
                        var migrated = MigrateLegacyRsrSettings(account);
                        migrated |= MigrateRotationDefaults(account);
                        if (migrated && SaveAccount(account.AccountId))
                            log.Information($"Migrated combat settings for account {account.AccountId}");
                        log.Information($"Loaded account {account.AccountId} ({account.AccountAlias}) with {account.Characters.Count} characters");
                    }
                }
                catch (Exception ex)
                {
                    log.Error($"Failed to load config file {file}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            log.Error($"Failed to enumerate config files: {ex.Message}");
        }
    }

    internal static bool MigrateRotationDefaults(AccountConfig account)
    {
        if (account.RotationDefaultsVersion >= AccountConfig.CurrentRotationDefaultsVersion)
            return false;

        if (account.DefaultConfig is { RsrAggroType: 0 } defaults)
            defaults.RsrAggroType = CharacterConfig.DefaultRsrAggroType;

        if (account.Characters != null)
        {
            foreach (var config in account.Characters.Values)
                if (config is { RsrAggroType: 0 })
                    config.RsrAggroType = CharacterConfig.DefaultRsrAggroType;
        }

        account.RotationDefaultsVersion = AccountConfig.CurrentRotationDefaultsVersion;
        return true;
    }

    internal static bool MigrateLegacyRsrSettings(AccountConfig account)
    {
        var migrated = account.DefaultConfig?.MigrateLegacyRsrOperatingMode() == true;
        if (account.Characters == null)
            return migrated;

        foreach (var config in account.Characters.Values)
            migrated |= config?.MigrateLegacyRsrOperatingMode() == true;

        return migrated;
    }

    private bool SaveAccount(string accountId)
    {
        if (!accounts.TryGetValue(accountId, out var account)) return false;

        try
        {
            var fileName = $"{accountId}_FrenRider.json";
            var filePath = Path.Combine(configDir, fileName);
            var json = JsonSerializer.Serialize(account, JsonOptions);
            File.WriteAllText(filePath, json);
            log.Debug($"Saved account {accountId}");
            return true;
        }
        catch (Exception ex)
        {
            log.Error($"Failed to save account {accountId}: {ex.Message}");
            return false;
        }
    }

    public static string FixNameCapitalization(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return input;

        var parts = input.Split('@');
        var charPart = parts[0].Trim();
        var serverPart = parts.Length > 1 ? parts[1].Trim() : "";

        charPart = string.Join(" ", charPart.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Length > 0
                ? char.ToUpper(w[0]) + (w.Length > 1 ? w[1..].ToLower() : "")
                : w));

        if (serverPart.Length > 0)
            serverPart = char.ToUpper(serverPart[0]) + (serverPart.Length > 1 ? serverPart[1..].ToLower() : "");

        return serverPart.Length > 0 ? $"{charPart}@{serverPart}" : charPart;
    }

    bool IDadProfileStore.TryResolveOrCreateRemoteProfile(
        string ownerId,
        string islandId,
        string characterId,
        string displayLabel,
        out RemoteProfileRow? row,
        out string code)
        => TryResolveOrCreateRemoteProfile(ownerId, islandId, characterId, displayLabel, out row, out code);

    bool IDadProfileStore.TryGetLocalActiveConfig(out CharacterConfig? activeConfig)
        => TryGetLocalActiveConfig(out activeConfig);

    bool IDadProfileStore.TryInstallTemporaryProfile(DadProfileIdentity identity, CharacterConfig config)
        => TryInstallTemporaryProfile(identity, config);

    bool IDadProfileStore.TryReleaseTemporaryProfile(DadProfileIdentity identity)
        => TryReleaseTemporaryProfile(identity);

    bool IDadProfileStore.HasTemporaryProfile => HasTemporaryProfile;

    bool IDadProfileStore.TryReplaceActiveProfilePermanently(CharacterConfig incoming)
        => TryReplaceActiveProfilePermanently(incoming);

    void IDadProfileStore.ReleaseTemporaryProfileOnUnload()
        => ReleaseTemporaryProfileOnUnload();
}
