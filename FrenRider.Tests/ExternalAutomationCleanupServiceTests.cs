using FrenRider.Models;
using FrenRider.Services;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dalamud.Game.ClientState;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace FrenRider.Tests;

[Collection("Questing combat lifecycle")]
public sealed class ExternalAutomationCleanupServiceTests
{
    [Theory]
    [InlineData("GodMod", "preset")]
    [InlineData("GodMod", "force-disabled")]
    [InlineData("GodMod", "ai-state")]
    [InlineData("GodMod", "owned")]
    [InlineData("BossModReborn", "preset")]
    [InlineData("BossModReborn", "force-disabled")]
    [InlineData("BossModReborn", "ai-state")]
    [InlineData("BossModReborn", "owned")]
    public void AiOnlyRefreshPreservesNewerNativeOwnershipAndStillHonorsExplicitOff(string internalName, string state)
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: internalName) { ManualTarget = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, internalName == "GodMod" ? 5 : 0,
            commandSender: native.SendCommand);
        runtime.StopActivity();
        runtime.Profile.RotationType = 2; // RSR None remains unrelated to the selected BMR/GodMod host.
        Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.False(native.AiEnabled);
        switch (state)
        {
            case "preset": native.Active = ["External"]; break;
            case "force-disabled": native.ForceDisabled = true; break;
            case "ai-state": native.AiEnabled = true; break;
        }
        native.Writes.Clear();
        runtime.Profile.BossModAI = 0;
        runtime.Call("TrackCombatSettingsChanges", runtime.Profile, 1L);
        runtime.Call("TryApplyPendingCombatSettingsRefresh", runtime.Profile, long.MaxValue, false, false);
        var applied = (CombatSettingsSnapshot)runtime.CombatField("lastAppliedCombatSettings")!;
        var prefix = internalName == "GodMod" ? "/gmai" : "/bmrai";

        if (state == "owned")
        {
            Assert.Equal(0, applied.BossModAI);
            Assert.True(native.AiEnabled);
            Assert.False(native.ManualTarget);
            Assert.Contains($"{prefix} on", native.Writes);
            runtime.Profile.BossModAI = 1;
            runtime.Call("TrackCombatSettingsChanges", runtime.Profile, 2L);
            runtime.Call("TryApplyPendingCombatSettingsRefresh", runtime.Profile, long.MaxValue, false, false);
            Assert.False(native.AiEnabled);
            Assert.True(native.ManualTarget);
            Assert.Contains($"{prefix} off", native.Writes);
        }
        else
        {
            Assert.Equal(1, applied.BossModAI);
            Assert.Equal(state == "preset" ? new[] { "External" } : Array.Empty<string>(), native.Active);
            Assert.Equal(state == "force-disabled", native.ForceDisabled);
            Assert.Equal(state == "ai-state", native.AiEnabled);
            Assert.True(native.ManualTarget);
            Assert.Equal(7.5, native.Distance);
            Assert.Empty(native.Writes); // Refuse before forbidactions, targeting, distance or AI writes.
            Assert.False(service.SendBossModAiCommand("/bmrai on", native.SendCommand));
            Assert.False(service.SendBossModAiCommand("/bmrai follow Slot1", native.SendCommand));
            Assert.Empty(native.Writes);
            Assert.Contains("owned elsewhere", service.LastStatus);
        }

        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        if (state == "preset") Assert.Equal(new[] { "External" }, native.Active);
        if (state == "force-disabled") Assert.True(native.ForceDisabled);
        Assert.Equal(state == "ai-state", native.AiEnabled);
        Assert.Equal(2, runtime.Profile.RotationType);
    }

    [Theory]
    [InlineData("GodMod", 0)]
    [InlineData("GodMod", 1)]
    [InlineData("GodMod", 2)]
    [InlineData("GodMod", 3)]
    [InlineData("BossModReborn", 0)]
    [InlineData("BossModReborn", 1)]
    [InlineData("BossModReborn", 2)]
    [InlineData("BossModReborn", 3)]
    public void BmrActivationTargetsThroughTheLoadedBackendIndependentlyOfRsrMode(string internalName, int rsrMode)
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: internalName) { ManualTarget = true };
        using var service = native.CreateService();
        var provider = internalName == "GodMod" ? "GodMod" : "BMR";
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, internalName == "GodMod" ? 5 : 0,
            commandSender: command => !(internalName == "GodMod" && command.StartsWith("/bmrai ", StringComparison.Ordinal))
                && native.SendCommand(command));
        runtime.StopActivity();
        runtime.Profile.RotationType = rsrMode;
        runtime.Profile.BossModAI = 0;
        var prefix = internalName == "GodMod" ? "/gmai" : "/bmrai";

        Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.False(native.ManualTarget);
        Assert.True(native.AiEnabled);
        Assert.Equal("Next", native.Selector);
        Assert.Equal("Next", runtime.Combat.ActivePreset);
        Assert.Contains($"{prefix} prefdistance 1.5", native.Writes);
        Assert.Contains($"{prefix} manualtarget off", native.Writes);
        Assert.Contains($"{prefix} on", native.Writes);

        runtime.Call("DeactivateRotation", runtime.Profile);
        Assert.False(native.ManualTarget); // RSR None/Manual must not release another provider's targeting.
        runtime.Profile.BossModAI = 1;
        Assert.Equal(true, runtime.Call("ApplyConfiguredBossModAiState", runtime.Profile, provider, "explicit off"));
        Assert.True(native.ManualTarget);
        Assert.False(native.AiEnabled);
        Assert.Contains($"{prefix} off", native.Writes);

        runtime.Profile.BossModAI = 0;
        Assert.Equal(true, runtime.Call("ApplyConfiguredBossModAiState", runtime.Profile, provider, "resume"));
        Assert.False(native.ManualTarget);
        native.ManualTarget = true; // A later native manual-target choice belongs to its new owner.
        native.Writes.Clear();
        Assert.Equal(false, runtime.Call("ApplyConfiguredBossModAiState", runtime.Profile, provider, "foreign targeting"));
        Assert.True(native.ManualTarget);
        Assert.DoesNotContain($"{prefix} manualtarget off", native.Writes);
        Assert.DoesNotContain($"{prefix} on", native.Writes);

        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.True(native.ManualTarget);
        Assert.Equal("Original", native.Selector);
        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.Equal(rsrMode, runtime.Profile.RotationType);
    }

    [Theory]
    [InlineData("GodMod")]
    [InlineData("BossModReborn")]
    public void ExplicitNativeProviderActivatesAndRestoresItsOwnBackend(string internalName)
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: internalName);
        var snapshot = new BossModExternalAutomationSnapshotProvider(native.Interface, native.Log).Capture("account", "character");
        Assert.True(internalName == "GodMod" ? snapshot.GodMod!.IsAvailable : snapshot.Bmr.IsAvailable);
        using var service = native.CreateService();
        var provider = internalName == "GodMod" ? "GodMod" : "BMR";
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        Assert.Equal(new[] { "null" }, native.Active);
        Assert.Equal("null", native.Selector);
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.Equal("Original", native.Selector);
        Assert.Empty(native.Warnings);
    }

    [Fact]
    public void FreshGodModNullSelectorAndEmptyRuntimeActivateAndRestoreExactly()
    {
        var native = new NativeBossModProvider("BMR", string.Empty, internalName: "GodMod") { Selector = null };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("GodMod", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("GodMod", "null"));
        Assert.Equal(new[] { "null" }, native.Active);
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Empty(native.Active);
        Assert.Null(native.Selector);
        Assert.False(native.ForceDisabled);
        Assert.Empty(native.Warnings);
    }

    [Fact]
    public void MissingEmptySelectorRestorationCapabilityDoesNotVetoPresetSelection()
    {
        var native = new NativeBossModProvider("BMR", string.Empty, internalName: "GodMod", exposeExactSelectorRestore: false)
            { Selector = string.Empty };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("GodMod", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("GodMod", "null"));
        Assert.Equal(new[] { "null" }, native.Active);
        Assert.Equal("null", native.Selector);
    }

    [Theory]
    [InlineData("GodMod", "", false)]
    [InlineData("BossModReborn", "", false)]
    [InlineData("GodMod", "Original", true)]
    [InlineData("BossModReborn", "Original", true)]
    public void ExactEmptySavedSelectorRestoresThroughItsOwnedNativeManager(string internalName, string runtime, bool aiActive)
    {
        var native = new NativeBossModProvider("BMR", runtime, internalName: internalName)
            { Selector = string.Empty, AiEnabled = aiActive, CachedPresetName = "Other" };
        using var service = native.CreateService();
        var provider = internalName == "GodMod" ? "GodMod" : "BMR";
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        Assert.Equal("null", native.CachedPresetName);
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Equal(string.Empty, native.Selector);
        Assert.Null(native.CachedPresetName);
        Assert.Null(native.BehaviorPresetName);
        Assert.Equal(aiActive, native.AiEnabled);
        Assert.Equal(runtime.Length == 0 ? Array.Empty<string>() : new[] { runtime }, native.Active);
        Assert.Equal(1, native.ExactSelectorRestores);
        Assert.Equal(1, native.ModifiedNotifications);
        Assert.Empty(native.Warnings);
    }

    [Fact]
    public void UnrestorableManagerConfigDoesNotVetoPresetSelection()
    {
        var native = new NativeBossModProvider("BMR", string.Empty, internalName: "GodMod") { Selector = string.Empty };
        var manager = native.ConfigRoot.GetType().Assembly.GetType("BossMod.AI.AIManager")!;
        var config = manager.GetField("_config", BindingFlags.Static | BindingFlags.NonPublic)!;
        config.SetValue(null, Activator.CreateInstance(config.FieldType));
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("GodMod", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("GodMod", "null"));
        Assert.Equal(new[] { "null" }, native.Active);
        Assert.Equal("null", native.Selector);
    }

    [Theory]
    [InlineData("Original")]
    [InlineData("")]
    public void OwnedGodModPresetDoesNotRestoreIntoAReplacementBmr(string selector)
    {
        var original = new NativeBossModProvider("BMR", "Original", internalName: "GodMod") { Selector = selector };
        var replacement = new NativeBossModProvider("BMR", "Next");
        using var service = original.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("GodMod", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("GodMod", "null"));
        original.Writes.Clear();
        original.InstalledPluginsOverride = new[] { replacement.Exposed };
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Empty(original.Writes);
        Assert.Empty(replacement.Writes);
        Assert.Equal(new[] { "Next" }, replacement.Active);
    }

    [Theory]
    [InlineData("GodMod", "BossModReborn", false)]
    [InlineData("GodMod", "BossModReborn", true)]
    [InlineData("GodMod", "GodMod", false)]
    [InlineData("GodMod", "GodMod", true)]
    [InlineData("BossModReborn", "GodMod", false)]
    [InlineData("BossModReborn", "GodMod", true)]
    public void ExternalCleanupDoesNotRestoreOrStopAReplacementBackend(string originalName, string replacementName, bool forceOff)
    {
        var original = new NativeBossModProvider("BMR", "Original", internalName: originalName);
        var replacement = new NativeBossModProvider("BMR", "Next", internalName: replacementName);
        var cleanup = new ExternalAutomationCleanupService(new NativeCommandSender(original),
            new BossModExternalAutomationSnapshotProvider(original.Interface, original.Log));
        cleanup.CaptureIfMissing("account", "character", "test");
        original.InstalledPluginsOverride = new[] { replacement.Exposed };
        var result = cleanup.Cleanup(new CharacterConfig
        {
            CleanupMode = forceOff ? FrenRiderCleanupMode.TurnEverythingOff : FrenRiderCleanupMode.RestoreSnapshot,
        }, "account", "character", "test");
        Assert.DoesNotContain(original.Writes, write => write.StartsWith("/bmrai", StringComparison.Ordinal)
            || write.StartsWith("/gmai", StringComparison.Ordinal) || write.StartsWith("BossMod.", StringComparison.Ordinal));
        Assert.Empty(replacement.Writes);
        Assert.Equal(new[] { "Next" }, replacement.Active);
        Assert.Contains(result.Commands, command => command.Contains("provider changed", StringComparison.Ordinal));
    }

    [Fact]
    public void GodModCleanupReportsAnUnreadableAiStateWithoutStartingFollow()
    {
        var native = new NativeBossModProvider("BMR", "Original", exposeStop: false, internalName: "GodMod")
            { FollowTarget = true, FollowSlot = 0 };
        native.ConfigRoot.GetType().Assembly.GetType("BossMod.AI.AIManager")!.GetField("Instance")!.SetValue(null, null);
        var snapshots = new BossModExternalAutomationSnapshotProvider(native.Interface, native.Log);
        Assert.Null(snapshots.Capture("account", "character").GodMod!.AiActive);
        var cleanup = new ExternalAutomationCleanupService(new NativeCommandSender(native),
            snapshots);
        cleanup.CaptureIfMissing("account", "character", "test");
        var result = cleanup.Cleanup(new CharacterConfig(), "account", "character", "test");
        Assert.Empty(native.Writes);
        Assert.NotEqual(ExternalAutomationCleanupState.Restored, result.State);
        Assert.Contains(result.Commands, command => command.Contains("unsupported by native commands", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(8)]
    [InlineData(63)]
    public void GodModCleanupReportsUnsupportedNativeFollowSlotsWithoutSendingAiCommands(int slot)
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: "GodMod")
            { FollowTarget = true, FollowSlot = slot, AiEnabled = true };
        var cleanup = new ExternalAutomationCleanupService(new NativeCommandSender(native),
            new BossModExternalAutomationSnapshotProvider(native.Interface, native.Log));
        cleanup.CaptureIfMissing("account", "character", "test");
        native.FollowSlot = 0;
        var result = cleanup.Cleanup(new CharacterConfig(), "account", "character", "test");
        Assert.Empty(native.Writes);
        Assert.Equal(0, native.FollowSlot);
        Assert.NotEqual(ExternalAutomationCleanupState.Restored, result.State);
        Assert.Contains(result.Commands, command => command.Contains("unsupported by native commands", StringComparison.Ordinal));
    }

    [Fact]
    public void NativeFollowParserRejectsSlotZeroAndActivatesAiForOneBasedSlots()
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: "GodMod") { FollowSlot = 3, AiEnabled = false };
        native.SendCommand("/gmai follow Slot0");
        Assert.Equal(3, native.FollowSlot);
        Assert.False(native.AiEnabled);
        native.SendCommand("/gmai follow Slot8");
        Assert.Equal(7, native.FollowSlot);
        Assert.True(native.AiEnabled);
        Assert.Empty(native.Active);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(0, true, false)]
    [InlineData(1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(7, false, false)]
    [InlineData(7, true, false)]
    [InlineData(0, false, true)]
    [InlineData(0, true, true)]
    [InlineData(1, false, true)]
    [InlineData(1, true, true)]
    [InlineData(7, false, true)]
    [InlineData(7, true, true)]
    public void GodModCleanupRestoresNativeFollowSlotAiAndRuntimeAfterAllAiTransitions(int slot, bool aiActive, bool forceDisabled)
    {
        var native = new NativeBossModProvider("BMR", "Original", forceDisabled, internalName: "GodMod")
        {
            FollowTarget = true, FollowSlot = slot, AiEnabled = aiActive,
        };
        using var autorot = native.CreateService();
        var cleanup = new ExternalAutomationCleanupService(new NativeCommandSender(native),
            new BossModExternalAutomationSnapshotProvider(native.Interface, native.Log), autorotIpcService: autorot);
        var config = new CharacterConfig();
        Assert.True(autorot.PrepareOwnedBossModSettings("GodMod", "account", "character", config));
        cleanup.CaptureIfMissing("account", "character", "test");
        Assert.True(autorot.ApplyBossModPreset("GodMod", "null"));
        native.FollowSlot = slot == 0 ? 1 : 0;
        cleanup.Cleanup(config, "account", "character", "test");
        Assert.Equal(slot, native.FollowSlot);
        Assert.Equal(aiActive, native.AiEnabled);
        Assert.Equal(forceDisabled, native.ForceDisabled);
        Assert.Equal(forceDisabled ? Array.Empty<string>() : new[] { "Original" }, native.Active);
        Assert.Equal("Original", native.Selector);
        Assert.Contains($"/gmai follow Slot{slot + 1}", native.Writes);
        Assert.Empty(native.Warnings);
    }

    [Fact]
    public void LegacyOptionalProviderStopIsNotRepeatedWhileBmrAcknowledgementIsUnavailable()
    {
        var native = new NativeBossModProvider("VBM", "Original");
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 1);
        var commands = new List<string>();
        runtime.SetCombatField("commandSender", (Func<string, bool>)(command =>
        {
            commands.Add(command);
            return true;
        }));
        var lease = runtime.InstallCoppeliaLease();
        var acquired = lease.Acquire("legacy-session");
        Assert.True(acquired.Ok);
        Assert.False(acquired.CombatSuppressed);
        Assert.NotEmpty(commands);
        var initialStops = commands.ToArray();

        Assert.True(lease.Heartbeat("legacy-session").Ok);
        Assert.True(lease.Acquire("legacy-session").Ok);
        Assert.Equal(initialStops, commands);
    }

    [Theory]
    [InlineData("confirmed", true, "BossModReborn")]
    [InlineData("ai-still-running", false, "BossModReborn")]
    [InlineData("runtime-write-rejected", false, "BossModReborn")]
    [InlineData("runtime-unreadable", false, "BossModReborn")]
    [InlineData("provider-unavailable", false, "BossModReborn")]
    [InlineData("provider-replaced", false, "BossModReborn")]
    [InlineData("native-stop-unavailable", false, "BossModReborn")]
    [InlineData("confirmed", true, "GodMod")]
    [InlineData("provider-replaced", false, "GodMod")]
    [InlineData("native-stop-unavailable", false, "GodMod")]
    public void CoppeliaAcknowledgementRequiresRealNativeAiAndRuntimeReadback(string state, bool expected, string internalName)
    {
        var native = new NativeBossModProvider("BMR", "Original", exposeStop: state != "native-stop-unavailable", internalName: internalName)
        {
            AiEnabled = true, IgnoreAiStop = state == "ai-still-running",
        };
        if (state == "runtime-write-rejected") native.RejectRuntimeWrite = true;
        if (state == "runtime-unreadable") native.UnavailableChannel = "BossMod.Presets.GetForceDisabled";
        if (state == "provider-unavailable") native.Loaded = false;
        if (state == "provider-replaced") native.RuntimeWriteCallback = native.Reload;
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, internalName == "GodMod" ? 5 : 0);
        var commands = new List<string>();
        runtime.SetCombatField("commandSender", (Func<string, bool>)(command =>
        {
            commands.Add(command);
            return true; // Dispatch alone is deliberately insufficient.
        }));
        var lease = runtime.InstallCoppeliaLease();
        var response = lease.Acquire("session");
        Assert.True(response.Ok);
        Assert.Equal(expected, response.CombatSuppressed);
        Assert.Equal(expected, lease.BuildStatus().CombatSuppressed);
        Assert.DoesNotContain("/bmrai off", commands); // No delayed chat stop exists after acknowledgement.
        Assert.DoesNotContain("/gmai off", commands);
        if (!expected) return;

        Assert.Equal(1, native.AiStops);
        Assert.False(native.AiEnabled);
        Assert.True(native.ForceDisabled);
        var stopCount = commands.Count;
        var nativeStops = native.AiStops;
        native.Active = ["Next"];
        native.ForceDisabled = false;
        runtime.Combat.Update();
        Assert.True(lease.Heartbeat("session").CombatSuppressed);
        Assert.Equal(stopCount, commands.Count);
        Assert.Equal(nativeStops, native.AiStops);
        Assert.Equal(new[] { "Next" }, native.Active);
        Assert.False(native.ForceDisabled);
        Assert.False(runtime.Combat.PrepareForEnableCombatSetup());
    }

    [Fact]
    public void DhogPresetAdaptationReplacesAllFourHealersWithoutChangingOtherStrategiesOrPassivePresets()
    {
        foreach (var (name, json) in ReadPackagedPresets())
        {
            Assert.Equal(json, AutorotIpcService.AdaptDhogHealerPreset(json, available: false));
            var adapted = AutorotIpcService.AdaptDhogHealerPreset(json, available: true);
            if (!name.StartsWith("FRENRIDER - ", StringComparison.Ordinal))
            {
                Assert.Equal(json, adapted);
                continue;
            }
            using var original = JsonDocument.Parse(json);
            using var updated = JsonDocument.Parse(adapted);
            var modules = updated.RootElement.GetProperty("Modules");
            Assert.Equal(name, updated.RootElement.GetProperty("Name").GetString());
            foreach (var job in new[] { "WHM", "SCH", "AST", "SGE" })
            {
                var native = "BossMod.Autorotation.xan." + job;
                Assert.False(modules.TryGetProperty(native, out _));
                var before = original.RootElement.GetProperty("Modules");
                var expected = before.TryGetProperty(native, out var legacy) ? legacy
                    : before.GetProperty("BMRVariantModulePack.Autorotation.Dhog.Dhog" + job);
                Assert.True(JsonElement.DeepEquals(expected,
                    modules.GetProperty("BMRVariantModulePack.Autorotation.Dhog.Dhog" + job)));
            }
            Assert.False(modules.TryGetProperty("BossMod.Autorotation.xan.HealerAI", out _));
            foreach (var module in original.RootElement.GetProperty("Modules").EnumerateObject()
                         .Where(module => module.Name is not ("BossMod.Autorotation.xan.WHM" or "BossMod.Autorotation.xan.SCH"
                             or "BossMod.Autorotation.xan.AST" or "BossMod.Autorotation.xan.SGE" or "BossMod.Autorotation.xan.HealerAI")))
                Assert.True(JsonElement.DeepEquals(module.Value, modules.GetProperty(module.Name)));
        }
    }

    [Fact]
    public void DhogAvailabilityRequiresBothTheRegisteredModuleAndItsExactNativeNameLookup()
    {
        var dynamicAssembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("DhogRegistryTest"), AssemblyBuilderAccess.Run);
        var module = dynamicAssembly.DefineDynamicModule("Registry");
        try
        {
            foreach (var job in new[] { "WHM", "SCH", "AST", "SGE" })
            {
                var name = "BMRVariantModulePack.Autorotation.Dhog.Dhog" + job;
                var type = module.DefineType(name, TypeAttributes.Public).CreateType()!;
                DhogRegistry.Names[name] = type;
                DhogRegistry.Modules[type] = new object();
            }
            Assert.True(AutorotIpcService.HasDhogHealers(AutorotIpcService.ReadDhogHealerModules(typeof(DhogRegistry))));
            DhogRegistry.Modules.Remove(DhogRegistry.Names["BMRVariantModulePack.Autorotation.Dhog.DhogSCH"]);
            Assert.False(AutorotIpcService.HasDhogHealers(AutorotIpcService.ReadDhogHealerModules(typeof(DhogRegistry))));
            DhogRegistry.Modules[typeof(string)] = new object();
            DhogRegistry.Names["BMRVariantModulePack.Autorotation.Dhog.DhogSCH"] = typeof(string);
            Assert.False(AutorotIpcService.HasDhogHealers(AutorotIpcService.ReadDhogHealerModules(typeof(DhogRegistry))));
            Assert.Empty(AutorotIpcService.ReadDhogHealerModules(null));
        }
        finally
        {
            DhogRegistry.Modules.Clear();
            DhogRegistry.Names.Clear();
        }
    }

    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("missing", false)]
    [InlineData("setting", false)]
    [InlineData("native-healer", false)]
    public void DhogHealerReadbackRejectsDroppedModulesStrategiesAndCompetingNativeHealers(string change, bool expected)
    {
        var json = ReadPackagedPresets()["FRENRIDER - RANGED"];
        var actual = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        var modules = actual["Modules"]!.AsObject();
        if (change == "missing") modules.Remove("BMRVariantModulePack.Autorotation.Dhog.DhogSCH");
        if (change == "setting") modules["BMRVariantModulePack.Autorotation.Dhog.DhogWHM"] = new System.Text.Json.Nodes.JsonArray();
        if (change == "native-healer") modules["BossMod.Autorotation.xan.HealerAI"] = new System.Text.Json.Nodes.JsonArray();
        Assert.Equal(expected, AutorotIpcService.MatchesDhogHealerPreset(json, actual.ToJsonString()));
    }

    [Fact]
    public void MissingDhogRotationsWarnOnceAndDoNotRewriteManualPresetsOrOptionalProviders()
    {
        var native = new NativeBossModProvider("BMR", "Original");
        using var service = native.CreateService();
        var warnings = new List<string>();
        Assert.True(service.PrepareDhogHealerRotations(24, "VBM", true, warnings.Add));
        Assert.True(service.PrepareDhogHealerRotations(19, "BMR", true, warnings.Add));
        Assert.Empty(warnings);
        Assert.True(service.PrepareDhogHealerRotations(6, "BMR", true, warnings.Add));
        Assert.True(service.PrepareDhogHealerRotations(24, "BMR", true, warnings.Add));
        Assert.Empty(warnings);
        Assert.False(service.PrepareDhogHealerRotations(6, "BMR", false, warnings.Add));
        Assert.False(service.PrepareDhogHealerRotations(24, "BMR", false, warnings.Add));
        Assert.Equal(new[] { "Could not find God Mod Companion rotations" }, warnings);
        Assert.Equal(0, native.PresetCreates);
        Assert.Equal(new[] { "Original" }, native.Active);
    }

    [Theory]
    [InlineData("BMR", "BossModReborn")]
    [InlineData("GodMod", "GodMod")]
    public void CompanionSuiteRepairUsesTheSelectedBackend(string provider, string backend)
    {
        var native = new NativeBossModProvider(provider, "Original", internalName: backend);
        var gmc = new NativeBossModProvider("BMR", "", internalName: "BMRVariantLoader");
        using var service = native.CreateService();
        Assert.True(service.EnsureCompanionSuite(provider));
        Assert.Empty(native.Writes);

        native.InstalledPluginsOverride = [native.Exposed, gmc.Exposed];
        native.GmcReady = true;
        Assert.True(service.EnsureCompanionSuite(provider));
        Assert.Equal([AutorotIpcService.GmcSuiteEnsureChannel + " " + backend], native.Writes);

        native.GmcReady = false;
        Assert.False(service.EnsureCompanionSuite(provider));
        Assert.Contains(backend, service.LastStatus);

        native.UnavailableChannel = AutorotIpcService.GmcSuiteEnsureChannel;
        Assert.True(service.EnsureCompanionSuite(provider));
    }

    [Theory]
    [InlineData("BMR", "BossModReborn")]
    [InlineData("GodMod", "GodMod")]
    public void CompanionSuiteRepairRunsOncePerDutyEntry(string provider, string backend)
    {
        var native = new NativeBossModProvider(provider, "Original", internalName: backend);
        var gmc = new NativeBossModProvider("BMR", "", internalName: "BMRVariantLoader");
        native.InstalledPluginsOverride = [native.Exposed, gmc.Exposed];
        using var service = native.CreateService();
        var plugin = (Plugin)RuntimeHelpers.GetUninitializedObject(typeof(Plugin));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(Plugin).GetField("<AutorotIpcService>k__BackingField", flags)!.SetValue(plugin, service);
        var onZoneInit = typeof(Plugin).GetMethod("OnZoneInit", flags)!;
        void EnterZone(uint dutyId)
        {
            var args = RuntimeHelpers.GetUninitializedObject(typeof(ZoneInitEventArgs));
            typeof(ZoneInitEventArgs).GetProperty(nameof(ZoneInitEventArgs.ContentFinderCondition))!
                .SetValue(args, new Lumina.Excel.RowRef<Lumina.Excel.Sheets.ContentFinderCondition>(null, dutyId));
            onZoneInit.Invoke(plugin, [args]);
        }

        var repair = AutorotIpcService.GmcSuiteEnsureChannel + " " + backend;
        EnterZone(0);
        Assert.Empty(native.Writes);
        EnterZone(15);
        EnterZone(15);
        Assert.Equal([repair], native.Writes);
        EnterZone(0);
        EnterZone(15);
        Assert.Equal([repair, repair], native.Writes);
        Assert.Equal(["Original"], native.Active);
    }

    private static class DhogRegistry
    {
        public static readonly System.Collections.IDictionary Modules = new System.Collections.Hashtable();
        public static readonly Dictionary<string, Type> Names = new();
        public static Type? FindType(string name) => Names.GetValueOrDefault(name);
    }

    [Theory]
    [InlineData(true, "FishingCleanup", true)]
    [InlineData(false, "FishingCleanup", false)]
    [InlineData(true, "Fishing", false)]
    [InlineData(true, "Engine", false)]
    [InlineData(false, "Idle", false)]
    public void VermaxionCleanupDefersAutomaticRepairDiscardWithoutBlockingItsDesynth(bool busy, string activity, bool expected)
    {
        var json = JsonSerializer.Serialize(new { version = 1, isBusy = busy, activity });
        Assert.Equal(expected, AutomationService.ReadVermaxionCleanupOwnership(json));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("{\"version\":2,\"isBusy\":false,\"activity\":\"Idle\"}")]
    [InlineData("{\"version\":1,\"isBusy\":\"false\",\"activity\":\"Idle\"}")]
    public void UnreadableVermaxionCleanupOwnershipCannotAdmitCompetingAutomaticWork(string json)
        => Assert.ThrowsAny<Exception>(() => AutomationService.ReadVermaxionCleanupOwnership(json));

    [Theory]
    [InlineData("Idle", false, false)]
    [InlineData("PendingExit", true, false)]
    [InlineData("WaitingStart", true, false)]
    [InlineData("Running", true, false)]
    [InlineData("RetryWait", true, false)]
    [InlineData("Completed", false, false)]
    [InlineData("Failed", false, true)]
    public void PostDutyDesynthHandoffReportsOnlyTheConfiguredCurrentCharacterFlow(string state, bool pending, bool failed)
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2);
        runtime.Profile.EnableAutoDesynth = true;
        runtime.SetAutoDesynth(state);
        using (var snapshot = JsonDocument.Parse(runtime.Automation.GetAutoDesynthStatusJson()))
        {
            Assert.Equal("frenrider.auto-desynth/v1", snapshot.RootElement.GetProperty("schema").GetString());
            Assert.Equal(pending, snapshot.RootElement.GetProperty("pending").GetBoolean());
            Assert.Equal(failed, snapshot.RootElement.GetProperty("failed").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, snapshot.RootElement.GetProperty("dutyCompletedAtUtc").ValueKind);
        }
        runtime.Profile.EnableAutoDesynth = false;
        using (var snapshot = JsonDocument.Parse(runtime.Automation.GetAutoDesynthStatusJson()))
            Assert.False(snapshot.RootElement.GetProperty("pending").GetBoolean());
        runtime.Profile.EnableAutoDesynth = true;
        runtime.Profile.Enabled = false;
        using (var snapshot = JsonDocument.Parse(runtime.Automation.GetAutoDesynthStatusJson()))
            Assert.False(snapshot.RootElement.GetProperty("pending").GetBoolean());
        runtime.Profile.Enabled = true;
        runtime.ContentId = 2;
        using (var snapshot = JsonDocument.Parse(runtime.Automation.GetAutoDesynthStatusJson()))
        {
            Assert.False(snapshot.RootElement.GetProperty("pending").GetBoolean());
            Assert.False(snapshot.RootElement.GetProperty("failed").GetBoolean());
            Assert.Equal(JsonValueKind.Null, snapshot.RootElement.GetProperty("dutyCompletedAtUtc").ValueKind);
        }
    }

    [Theory]
    [InlineData("BMR", false, "Original")]
    [InlineData("BMR", false, "")]
    [InlineData("BMR", true, "")]
    [InlineData("VBM", false, "First|Second")]
    [InlineData("VBM", true, "")]
    public void OwnedPresetRestorationRetainsDistinctOriginalRuntimeStates(string provider, bool disabled, string names)
    {
        var original = Settings(names, disabled: disabled);
        var ownership = new BossModSettingsOwnership(provider, original);
        ownership.OwnRuntime(Settings("Owned").Runtime!);
        Assert.True(ownership.CanChangeRuntime(Settings("Owned")));
        Assert.True(BossModRuntimePresetState.Matches(original.Runtime, ownership.GetRuntimeCleanupTarget(Settings("Owned"), false)));
        var off = ownership.GetRuntimeCleanupTarget(Settings("Owned"), true)!;
        Assert.True(off.ForceDisabled);
        Assert.Empty(off.Names);
    }

    [Fact]
    public void RepeatedOwnChangesKeepTheFirstBaselineAndTreatFieldsIndependently()
    {
        var original = Settings("Original", selector: "Saved original", distance: 7.5);
        var ownership = new BossModSettingsOwnership("BMR", original);
        ownership.OwnRuntime(Settings("First").Runtime!);
        ownership.OwnStoredSelector("First");
        ownership.OwnDistance(1.5);
        var current = Settings("First", selector: "First", distance: 1.5);
        Assert.True(ownership.CanChangeRuntime(current));
        Assert.True(ownership.CanChangeDistance(current.PreferredDistance));
        ownership.OwnRuntime(Settings("Second").Runtime!);
        ownership.OwnStoredSelector("Second");
        ownership.OwnDistance(2.5);
        Assert.Same(original, ownership.Original);
        Assert.Equal("Saved original", ownership.Original.StoredAiSelector);
        Assert.Equal(7.5, ownership.Original.PreferredDistance);
        Assert.False(ownership.CanChangeRuntime(Settings("External", selector: "Second", distance: 2.5)));
        Assert.False(ownership.CanChangeDistance(3.5));
    }

    [Fact]
    public void ANewerExternalRuntimeIsPreservedInsteadOfTheSessionOriginal()
    {
        var ownership = new BossModSettingsOwnership("VBM", Settings("Original|Other original"));
        ownership.OwnRuntime(Settings("Owned").Runtime!);
        var external = Settings("External|Other external");
        Assert.Same(external.Runtime, ownership.GetRuntimeCleanupTarget(external, false));
        Assert.False(ownership.MatchesOwnedRuntime(external));
        Assert.False(ownership.MatchesOwnedRuntime(Settings("Other original|Original")));
    }

    [Fact]
    public void UnreadableOriginalsAndCurrentFieldsNeverAuthorizeMutation()
    {
        var unavailable = new BossModSettingsOwnership("BMR", BossModSettingsSnapshot.Unavailable);
        var current = Settings("Current");
        Assert.False(unavailable.CanChangeRuntime(current));
        Assert.False(unavailable.CanChangeDistance(1.5));
        var ownership = new BossModSettingsOwnership("BMR", current);
        Assert.False(ownership.CanChangeRuntime(BossModSettingsSnapshot.Unavailable));
        Assert.False(ownership.CanChangeDistance(null));
        Assert.Null(ownership.GetRuntimeCleanupTarget(BossModSettingsSnapshot.Unavailable, false));
    }

    [Fact]
    public void OwnedManualTargetRestoresItsBaselineAndPreservesExternalOrUnreadableState()
    {
        var ownership = new BossModSettingsOwnership("BMR", Settings("Original") with { ManualTarget = true });
        Assert.True(ownership.CanChangeManualTarget(true));
        Assert.Null(ownership.OwnedManualTarget);
        Assert.Null(ownership.GetManualTargetCleanupTarget(true));

        ownership.OwnManualTarget(false);
        Assert.False(ownership.OwnedManualTarget);
        Assert.True(ownership.CanChangeManualTarget(false));
        Assert.True(ownership.GetManualTargetCleanupTarget(false));

        Assert.False(ownership.CanChangeManualTarget(true));
        Assert.Null(ownership.GetManualTargetCleanupTarget(true));
        Assert.False(ownership.CanChangeManualTarget(null));
        Assert.Null(ownership.GetManualTargetCleanupTarget(null));

        ownership.ReleaseManualTarget();
        Assert.Null(ownership.OwnedManualTarget);
        Assert.Null(ownership.GetManualTargetCleanupTarget(false));
        Assert.True(ownership.CanChangeManualTarget(true));

        var unreadable = new BossModSettingsOwnership("BMR", Settings("Original"));
        Assert.False(unreadable.CanChangeManualTarget(true));
        Assert.False(unreadable.CanChangeManualTarget(false));
        Assert.False(unreadable.CanChangeManualTarget(null));
        unreadable.OwnManualTarget(false);
        Assert.Null(unreadable.GetManualTargetCleanupTarget(false));
        Assert.Null(unreadable.GetManualTargetCleanupTarget(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyConfirmedBmrAiCommandsCanOwnTheirImmediateRuntimeClear(bool enabled)
    {
        var original = Settings("Original", selector: "Stored");
        var ownership = new BossModSettingsOwnership("BMR", original);
        ownership.OwnRuntime(Settings("Owned", selector: "Owned").Runtime!);
        ownership.OwnStoredSelector("Owned");
        var before = Settings("Owned", selector: "Owned", ai: !enabled);
        var after = Settings("", selector: "Owned", ai: enabled);
        Assert.False(ownership.MatchesOwnedRuntime(after));
        ownership.ObserveAiCommand(before, after, enabled);
        Assert.True(ownership.MatchesOwnedRuntime(after));
        Assert.True(BossModRuntimePresetState.Matches(original.Runtime, ownership.GetRuntimeCleanupTarget(after, false)));
        var unrelated = Settings("Different", selector: "Owned", ai: enabled);
        Assert.False(ownership.MatchesOwnedRuntime(unrelated));
    }

    [Fact]
    public void BmrNullRuntimeAfterAPresetOnlyWriteDoesNotEstablishOwnership()
    {
        var ownership = new BossModSettingsOwnership("BMR", Settings("Original", selector: "Original"));
        ownership.OwnRuntime(Settings("Owned").Runtime!);
        ownership.OwnStoredSelector("Owned");
        Assert.False(ownership.MatchesOwnedRuntime(Settings("", selector: "Owned", ai: true)));
        Assert.False(ownership.CanChangeRuntime(Settings("", selector: "Owned", ai: true)));
    }

    [Fact]
    public void RejectedAiReadbackAndUnexpectedRuntimeChangesDoNotClaimWrites()
    {
        var ownership = new BossModSettingsOwnership("BMR", Settings("Original", selector: "Original", ai: false));
        ownership.ObserveAiCommand(Settings("Original", ai: false), Settings("", ai: false), enabled: true);
        Assert.Null(ownership.OwnedRuntime);
        ownership.ObserveAiCommand(Settings("Original", ai: false), Settings("External", ai: true), enabled: true);
        Assert.Null(ownership.OwnedRuntime);
    }

    [Fact]
    public void VbmDelayedAiEffectsPreserveTheOrderOfAllOtherPresets()
    {
        var original = Settings("Original|Other", ai: false);
        var ownership = new BossModSettingsOwnership("VBM", original);
        var owned = Settings("First|Second", ai: false);
        ownership.OwnRuntime(owned.Runtime!);
        ownership.ObserveAiCommand(owned, owned with { AiEnabled = true }, enabled: true);
        Assert.True(ownership.MatchesOwnedRuntime(Settings("First|Second|VBM Multibox", ai: true)));
        Assert.False(ownership.MatchesOwnedRuntime(Settings("Second|First|VBM Multibox", ai: true)));
        Assert.False(ownership.MatchesOwnedRuntime(Settings("First|Second|External|VBM Multibox", ai: true)));
        var beforeOff = Settings("First|Second|VBM Multibox", ai: true);
        ownership.ObserveAiCommand(beforeOff, beforeOff with { AiEnabled = false }, enabled: false);
        Assert.True(ownership.MatchesOwnedRuntime(Settings("First|Second", ai: false)));
        Assert.True(BossModRuntimePresetState.Matches(original.Runtime, ownership.GetRuntimeCleanupTarget(Settings("First|Second", ai: false), false)));
    }

    [Theory]
    [InlineData("en-US", "1.5", true)]
    [InlineData("de-DE", "1,5", true)]
    [InlineData("de-DE", "1.5", false)]
    [InlineData("en-US", "NaN", false)]
    [InlineData("en-US", "Infinity", false)]
    [InlineData("en-US", "PreferredDistance = 1.5", false)]
    public void PreferredDistanceAcceptsOnlyOneFiniteNativeCultureValue(string culture, string value, bool accepted)
    {
        Assert.Equal(accepted, AutorotIpcService.TryParsePreferredDistance(new[] { value }, CultureInfo.GetCultureInfo(culture), out var distance));
        if (accepted) Assert.Equal(1.5, distance);
        Assert.False(AutorotIpcService.TryParsePreferredDistance(new[] { value, "extra" }, CultureInfo.GetCultureInfo(culture), out _));
    }

    private static BossModSettingsSnapshot Settings(string names, bool disabled = false, string selector = "Saved", double distance = 1.5, bool ai = false)
        => new(new BossModRuntimePresetState(disabled, names.Length == 0 ? Array.Empty<string>() : names.Split('|')),
            true, selector, distance, ai);

    [Theory]
    [InlineData("BMR", "", false)]
    [InlineData("BMR", "Original", false)]
    [InlineData("BMR", "", true)]
    [InlineData("VBM", "", false)]
    [InlineData("VBM", "Original|Other", false)]
    [InlineData("VBM", "", true)]
    public void LiteralIpcWritesRestoreTheFirstCompleteRuntimeBaseline(string provider, string originalNames, bool disabled)
    {
        var native = new NativeBossModProvider(provider, originalNames, disabled);
        using var service = native.CreateService();
        var profile = new CharacterConfig();
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        Assert.Equal(new[] { "null" }, native.Active);
        Assert.False(native.ForceDisabled);
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.ApplyBossModPreset(provider, "Next"));
        Assert.Equal(new[] { "Next" }, native.Active);
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Equal(disabled, native.ForceDisabled);
        Assert.Equal(originalNames.Length == 0 ? Array.Empty<string>() : originalNames.Split('|'), native.Active);
        Assert.Equal("Original", native.Selector);
        Assert.Empty(native.Warnings);
    }

    [Theory]
    [InlineData("existing-passive")]
    [InlineData("stale-runtime")]
    [InlineData("unreadable-original-runtime")]
    [InlineData("missing-original-preset")]
    [InlineData("unrestorable-original-selector")]
    [InlineData("unreadable-catalog")]
    [InlineData("failed-cleanup")]
    [InlineData("no-session")]
    public void AutomaticBmrTankPresetIsAuthoritativeRegardlessOfRestorationState(string state)
    {
        var native = new NativeBossModProvider("BMR", "passive - ranged")
            { Selector = state == "unrestorable-original-selector" ? "Missing" : "passive - ranged", AiEnabled = true };
        using var service = native.CreateService();
        var profile = new CharacterConfig { Enabled = true, ConfigureRotationPresetManually = false };
        if (state == "unreadable-original-runtime")
            native.UnavailableChannel = "BossMod.Presets.GetForceDisabled";
        if (state != "no-session")
            Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", profile));
        native.UnavailableChannel = null;
        if (state == "stale-runtime")
        {
            native.Active = ["External"];
            native.Selector = "External";
            native.ForceDisabled = true;
        }
        if (state == "missing-original-preset")
            native.PresetDefinitions["passive - ranged"] = "{\"Name\":\"Renamed\"}";
        if (state == "unreadable-catalog")
        {
            var live = native.Exposed.GetType().GetField("instance")!.GetValue(native.Exposed)!;
            live.GetType().GetField("_rotationDB")!.SetValue(live, null);
        }
        if (state == "failed-cleanup")
        {
            Assert.True(service.ApplyBossModPreset("BMR", "Other"));
            native.RejectRuntimeWrite = true;
            service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
            native.RejectRuntimeWrite = false;
        }

        var preset = CombatService.SelectBossModPresetForProvider(profile, "BMR", ZoneType.Duty, false, "TANK");
        Assert.Equal("FRENRIDER - TANK", preset);
        Assert.True(service.ApplyBossModPreset("BMR", preset), service.LastStatus);
        Assert.Equal(new[] { preset }, native.Active);
        Assert.Equal(preset, native.Selector);
        Assert.False(native.ForceDisabled);
        if (state == "unreadable-original-runtime")
            Assert.True(service.CanResumeOwnedBossModAi(), service.LastStatus);

        native.Active = ["External"];
        native.Selector = "External";
        Assert.True(service.ApplyBossModPreset("BMR", preset), service.LastStatus);
        Assert.Equal(new[] { preset }, native.Active);
        Assert.Equal(preset, native.Selector);

        native.Reload();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", profile));
        Assert.True(service.ApplyBossModPreset("BMR", preset), service.LastStatus);
        Assert.Equal(new[] { preset }, native.Active);
    }

    [Fact]
    public void AutomaticBmrPresetConfirmsThePlannerHostsStoredSelector()
    {
        const string preset = "FRENRIDER - TANK";
        var native = new NativeBossModProvider("BMR", "Original", usePlanner: true);
        using var service = native.CreateService();

        Assert.True(service.ApplyBossModPreset("BMR", preset), service.LastStatus);
        Assert.Equal(preset, native.Selector);
        Assert.Equal(new[] { preset }, native.Active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutomaticBmrHealerStartsWithTheExistingRangedPreset(bool missingHealers)
    {
        const string preset = "FRENRIDER - RANGED";
        var native = new NativeBossModProvider("BMR", preset, exposeDhogHealers: true) { AiEnabled = false };
        var definition = System.Text.Json.Nodes.JsonNode.Parse(ReadPackagedPresets()[preset])!;
        var modules = definition["Modules"]!.AsObject();
        if (missingHealers)
            foreach (var key in modules.Select(module => module.Key).Where(key => key.StartsWith("BMRVariantModulePack.Autorotation.Dhog.", StringComparison.Ordinal)).ToArray())
                modules.Remove(key);
        modules["BossMod.Autorotation.xan.BRM"] = new System.Text.Json.Nodes.JsonArray();
        native.PresetDefinitions[preset] = definition.ToJsonString();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 0,
            commandSender: native.SendCommand);
        runtime.PlayerHp = 100;
        runtime.PlayerJobId = 24; // White Mage
        runtime.Profile.ConfigureRotationPresetManually = false;
        runtime.Profile.BossModAI = 0;
        runtime.Profile.ActivationMode = FrenRiderActivationMode.AlwaysOn;
        runtime.StopActivity();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", runtime.Profile));

        Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.Equal(preset, runtime.Combat.ActivePreset);
        Assert.Equal(preset, native.Selector);
        Assert.Contains("BossMod.Presets.SetActive " + preset, native.Writes);
        Assert.Contains("/bmrai on", native.Writes);
        Assert.True(native.AiEnabled);
        Assert.Equal(missingHealers ? 1 : 0, native.PresetCreates);
        using var selected = JsonDocument.Parse(native.PresetDefinitions[preset]);
        var selectedModules = selected.RootElement.GetProperty("Modules");
        Assert.True(selectedModules.TryGetProperty("BMRVariantModulePack.Autorotation.Dhog.DhogWHM", out _));
        Assert.True(selectedModules.TryGetProperty("BossMod.Autorotation.xan.BRM", out _));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("Missing")]
    public void UnsupportedOriginalBmrSelectorsDoNotVetoPresetWrites(string? originalSelector)
    {
        var native = new NativeBossModProvider("BMR", "Original") { Selector = originalSelector };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("BMR", "null"));
        Assert.Equal(new[] { "null" }, native.Active);
        Assert.Equal("null", native.Selector);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Original", false)]
    [InlineData("", true)]
    [InlineData("Original", true)]
    public void UnsetBmrSelectorStartsAndRestoresTheOriginalSelection(string originalRuntime, bool callbackThrows)
    {
        var native = new NativeBossModProvider("BMR", originalRuntime) { Selector = null };
        if (callbackThrows)
            native.SelectorWriteCallback = () => throw new InvalidOperationException("selection changed before callback failure");
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("BMR", "null"));
        Assert.True(service.ApplyOwnedPreferredDistance(native.SendCommand, 1.5));

        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);

        Assert.Null(native.Selector);
        Assert.Equal(originalRuntime.Length == 0 ? Array.Empty<string>() : new[] { originalRuntime }, native.Active);
        Assert.Equal(7.5, native.Distance);
        Assert.False(native.ForceDisabled);
        Assert.Contains("BossMod.AI.SetPreset ", native.Writes);
        Assert.Empty(native.Warnings);
    }

    [Theory]
    [InlineData("BMR")]
    [InlineData("VBM")]
    public void RuntimeCleanupConfirmsAWriteThatMutatesBeforeThrowing(string provider)
    {
        var native = new NativeBossModProvider(provider, "Original");
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        native.RuntimeWriteCallback = () => throw new InvalidOperationException("runtime changed before callback failure");

        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);

        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.Equal("Original", native.Selector);
        Assert.Empty(native.Warnings);
    }

    [Theory]
    [InlineData("BMR")]
    [InlineData("VBM")]
    public void ReadbackLossBetweenCleanupPhasesRetainsTheOriginalForExplicitRecovery(string provider)
    {
        var native = new NativeBossModProvider(provider, "Original");
        using var service = native.CreateService();
        var profile = new CharacterConfig();
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        Assert.True(service.BeginOwnedBossModCleanup("account", "character"));
        native.UnavailableChannel = provider == "BMR" ? "BossMod.Presets.GetActive" : "BossMod.Presets.GetActiveList";

        Assert.False(service.EndOwnedBossModCleanup(turnEverythingOff: false));
        native.UnavailableChannel = null;
        Assert.False(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.BeginOwnedBossModCleanup("account", "character"));
        Assert.True(service.EndOwnedBossModCleanup(turnEverythingOff: false));
        Assert.Equal(new[] { "Original" }, native.Active);
    }

    [Fact]
    public void RejectedRuntimeWriteStillReleasesTheConfirmedPartialSelectorWrite()
    {
        var native = new NativeBossModProvider("BMR", "Original") { RejectRuntimeWrite = true };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));
        Assert.False(service.ApplyBossModPreset("BMR", "null"));
        Assert.Equal("null", native.Selector);
        Assert.Equal(new[] { "Original" }, native.Active);
        native.RejectRuntimeWrite = false;
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Equal("Original", native.Selector);
        Assert.Equal(new[] { "Original" }, native.Active);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SelectorMutationThenCallbackExceptionUsesConfirmedReadback(bool duringActivation, bool duringCleanup)
    {
        var native = new NativeBossModProvider("BMR", "Original");
        native.SelectorWriteCallback = () =>
        {
            if (native.Selector == "null" && duringActivation || native.Selector == "Original" && duringCleanup)
                throw new InvalidOperationException("selector callback failed after mutation");
        };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));

        Assert.True(service.ApplyBossModPreset("BMR", "null"));
        Assert.Equal("null", native.Selector);
        Assert.Equal(new[] { "null" }, native.Active);

        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);

        Assert.Equal("Original", native.Selector);
        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.Empty(native.Warnings);
    }

    [Fact]
    public void SelectorExceptionBeforeMutationDoesNotClaimOrChangeRuntime()
    {
        var native = new NativeBossModProvider("BMR", "Original") { UnavailableChannel = "BossMod.AI.SetPreset" };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));

        Assert.False(service.ApplyBossModPreset("BMR", "null"));

        Assert.Equal("Original", native.Selector);
        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.Empty(native.Writes);
    }

    [Fact]
    public void SelectorCallbackExternalMutationIsPreservedWithoutClaimingTheRequestedWrite()
    {
        var native = new NativeBossModProvider("BMR", "Original");
        native.SelectorWriteCallback = () =>
        {
            native.Selector = "External";
            throw new InvalidOperationException("selector callback changed the selection");
        };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));

        Assert.False(service.ApplyBossModPreset("BMR", "null"));
        native.SelectorWriteCallback = null;
        native.Writes.Clear();
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);

        Assert.Equal("External", native.Selector);
        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.Empty(native.Writes);
    }

    [Fact]
    public void SelectorRestoreCallbackKeepsNewerIndependentRuntimeAndDistance()
    {
        var native = new NativeBossModProvider("BMR", "Original");
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("BMR", "null"));
        Assert.True(service.ApplyOwnedPreferredDistance(native.SendCommand, 1.5));
        native.SelectorWriteCallback = () =>
        {
            native.Active = ["External"];
            native.Distance = 9.5;
            throw new InvalidOperationException("selector restored before an external distance change");
        };
        native.Writes.Clear();

        Assert.True(service.BeginOwnedBossModCleanup("account", "character"));
        Assert.True(service.SendBossModAiCommand("/bmrai off", native.SendCommand));
        Assert.Empty(native.Active);
        Assert.True(service.EndOwnedBossModCleanup(turnEverythingOff: false));

        Assert.Equal("Original", native.Selector);
        Assert.Equal(new[] { "External" }, native.Active);
        Assert.Equal(9.5, native.Distance);
        Assert.DoesNotContain(native.Writes, write => write.StartsWith("Configuration ", StringComparison.Ordinal));
        Assert.Empty(native.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectedPresetOverridesRuntimeChangesDuringSelectorCallback(bool callbackThrows)
    {
        var native = new NativeBossModProvider("BMR", "Original");
        native.SelectorWriteCallback = () =>
        {
            native.Active = ["External"];
            if (callbackThrows)
                throw new InvalidOperationException("selection changed before callback failure");
        };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));

        Assert.True(service.ApplyBossModPreset("BMR", "null"));
        Assert.Equal(new[] { "null" }, native.Active);
        Assert.Equal("null", native.Selector);
        native.SelectorWriteCallback = null;

        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);

        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.Equal("Original", native.Selector);
        Assert.Empty(native.Warnings);
    }

    [Fact]
    public void SelectorCallbackProviderReplacementCannotConfirmOwnershipIntoTheReplacement()
    {
        var native = new NativeBossModProvider("BMR", "Original");
        native.SelectorWriteCallback = native.Reload;
        using var service = native.CreateService();
        var profile = new CharacterConfig();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", profile));

        Assert.False(service.ApplyBossModPreset("BMR", "null"));
        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.Equal(new[] { "BossMod.AI.SetPreset null" }, native.Writes);

        native.SelectorWriteCallback = null;
        native.Writes.Clear();
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", profile));
        Assert.Empty(native.Writes);
        Assert.Equal("null", native.Selector);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void PreferredDistanceUsesConfirmedInvariantCommandsAndNativeCultureRestoration(string cultureName)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var native = new NativeBossModProvider("BMR", "Original");
            using var service = native.CreateService();
            Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));
            Assert.False(service.ApplyOwnedPreferredDistance(_ => true, 1.5));
            Assert.Equal(7.5, native.Distance);
            Assert.True(service.ApplyOwnedPreferredDistance(native.SendCommand, 1.5));
            Assert.Contains("/bmrai prefdistance 1.5", native.Writes);
            Assert.True(service.ApplyOwnedPreferredDistance(native.SendCommand, 2.5));
            service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
            Assert.Equal(7.5, native.Distance);
            Assert.Contains("Configuration " + 7.5.ToString("R", CultureInfo.CurrentCulture), native.Writes);
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Fact]
    public void CleanupPreservesNewerIndependentFieldsAcrossItsOwnBmrAiOffEffect()
    {
        var native = new NativeBossModProvider("BMR", "Original");
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("BMR", "null"));
        Assert.True(service.ApplyOwnedPreferredDistance(native.SendCommand, 1.5));
        native.Active = ["External"];
        native.Selector = "External";
        native.Distance = 9.5;
        native.AiEnabled = true;
        Assert.True(service.BeginOwnedBossModCleanup("account", "character"));
        Assert.True(service.SendBossModAiCommand("/bmrai off", native.SendCommand));
        Assert.Empty(native.Active);
        Assert.True(service.EndOwnedBossModCleanup(turnEverythingOff: false));
        Assert.Equal(new[] { "External" }, native.Active);
        Assert.Equal("External", native.Selector);
        Assert.Equal(9.5, native.Distance);
    }

    [Fact]
    public void VbmFollowTracksOnlyConfirmedNativeMultiboxEffectsAndRestoresOrderedPresets()
    {
        var native = new NativeBossModProvider("VBM", "Original|Other");
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("VBM", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("VBM", "null"));
        Assert.True(service.SendBossModAiCommand("/vbmai follow Slot1", native.SendCommand));
        native.Active.Add("VBM Multibox");
        Assert.True(service.BeginOwnedBossModCleanup("account", "character"));
        Assert.True(service.SendBossModAiCommand("/vbmai off", native.SendCommand));
        native.Active.Remove("VBM Multibox");
        Assert.True(service.EndOwnedBossModCleanup(turnEverythingOff: false));
        Assert.Equal(new[] { "Original", "Other" }, native.Active);
        Assert.False(native.AiEnabled);
    }

    [Theory]
    [InlineData("BMR")]
    [InlineData("VBM")]
    public void ExplicitForceOffRestoresOwnedFieldsWithoutReactivatingAnOriginalRuntime(string provider)
    {
        var native = new NativeBossModProvider(provider, "Original");
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        if (provider == "BMR")
            Assert.True(service.ApplyOwnedPreferredDistance(native.SendCommand, 1.5));
        Assert.True(service.BeginOwnedBossModCleanup("account", "character"));
        Assert.True(service.SendBossModAiCommand(provider == "VBM" ? "/vbmai off" : "/bmrai off", native.SendCommand));
        Assert.True(service.EndOwnedBossModCleanup(turnEverythingOff: true));
        Assert.True(native.ForceDisabled);
        Assert.Empty(native.Active);
        Assert.Equal("Original", native.Selector);
        Assert.Equal(7.5, native.Distance);
        Assert.False(native.AiEnabled);
    }

    [Theory]
    [InlineData("BMR")]
    [InlineData("VBM")]
    public void ProviderReloadReportsIncompleteOldCleanupAndCapturesOnlyTheReplacementBaseline(string provider)
    {
        var native = new NativeBossModProvider(provider, "Original");
        using var service = native.CreateService();
        var profile = new CharacterConfig();
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        native.Reload();
        native.Active = ["Reloaded"];
        native.Selector = "Reloaded";
        native.Writes.Clear();
        Assert.False(service.BeginOwnedBossModCleanup("account", "character"));
        Assert.False(service.SendBossModAiCommand(provider == "BMR" ? "/bmrai off" : "/vbmai off", native.SendCommand));
        Assert.False(service.EndOwnedBossModCleanup(turnEverythingOff: false));
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.Contains(native.Warnings, warning => warning.Contains("reloaded"));
        Assert.Empty(native.Writes);
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Equal(new[] { "Reloaded" }, native.Active);
        Assert.Equal("Reloaded", native.Selector);
        Assert.Empty(native.Writes);
    }

    [Theory]
    [InlineData("BMR", "Original")]
    [InlineData("VBM", "Original|Other")]
    public void IncompleteCleanupRetainsTheFirstBaselineUntilExplicitMatchingCleanup(string provider, string original)
    {
        var native = new NativeBossModProvider(provider, original);
        using var service = native.CreateService();
        var profile = new CharacterConfig();
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        native.RejectRuntimeWrite = true;
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Equal(new[] { "null" }, native.Active);

        native.RejectRuntimeWrite = false;
        native.Writes.Clear();
        for (var frame = 0; frame < 3; frame++)
        {
            service.ObserveOwnedBossModIdentity(provider, "other account", "other character", new CharacterConfig());
            Assert.False(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
            Assert.False(service.PrepareOwnedBossModSettings(provider, "other account", "other character", new CharacterConfig()));
        }
        Assert.False(service.ApplyOwnedPreferredDistance(native.SendCommand, 2.5));
        Assert.False(service.DisableOwnedBossModRuntime());
        Assert.False(service.SendBossModAiCommand(provider == "BMR" ? "/bmrai on" : "/vbmai on", native.SendCommand));
        Assert.False(service.BeginOwnedBossModCleanup("other account", "other character"));
        Assert.False(service.EndOwnedBossModCleanup(turnEverythingOff: false));
        Assert.Empty(native.Writes);

        Assert.True(service.BeginOwnedBossModCleanup("account", "character"));
        Assert.True(service.EndOwnedBossModCleanup(turnEverythingOff: false));
        Assert.Equal(original.Split('|'), native.Active);
        Assert.Equal("Original", native.Selector);
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
    }

    [Theory]
    [InlineData("BMR")]
    [InlineData("VBM")]
    public void ExplicitCleanupAfterAnIncompleteAttemptPreservesNewerExternalState(string provider)
    {
        var native = new NativeBossModProvider(provider, "Original");
        using var service = native.CreateService();
        var profile = new CharacterConfig();
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.ApplyBossModPreset(provider, "null"));
        if (provider == "BMR")
            Assert.True(service.ApplyOwnedPreferredDistance(native.SendCommand, 1.5));
        native.RejectRuntimeWrite = true;
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);

        native.RejectRuntimeWrite = false;
        native.Active = ["External"];
        native.Selector = "External";
        native.Distance = 9.5;
        native.Writes.Clear();
        Assert.False(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));

        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);

        Assert.Equal(new[] { "External" }, native.Active);
        Assert.Equal("External", native.Selector);
        Assert.Equal(9.5, native.Distance);
        Assert.Empty(native.Writes);
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.ApplyBossModPreset(provider, "Next"));
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Equal(new[] { "External" }, native.Active);
        Assert.Equal("External", native.Selector);
    }

    [Fact]
    public void UnreadableCurrentDistanceReportsPartialCleanupWithoutGuessingAValue()
    {
        var native = new NativeBossModProvider("BMR", "Original");
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyOwnedPreferredDistance(native.SendCommand, 1.5));
        native.UnavailableChannel = "BossMod.Configuration";
        native.Writes.Clear();
        Assert.False(service.BeginOwnedBossModCleanup("account", "character"));
        Assert.False(service.EndOwnedBossModCleanup(turnEverythingOff: false));
        Assert.Empty(native.Writes);
        Assert.Equal(1.5, native.Distance);
        Assert.Contains("unreadable", service.LastStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyVbmSnapshotUsesItsLiveAutomaticAiEnabledSetting(bool enabled)
    {
        var native = new NativeBossModProvider("VBM", "Original") { AiEnabled = enabled };
        var snapshotProvider = new BossModExternalAutomationSnapshotProvider(native.Interface, native.Log);
        var captured = snapshotProvider.Capture("account", "character");
        Assert.True(captured.Vbm.IsAvailable);
        Assert.Equal(enabled, captured.Vbm.AiActive);
        using var autorot = native.CreateService();
        var cleanup = new ExternalAutomationCleanupService(new NativeCommandSender(native), snapshotProvider,
            autorotIpcService: autorot);
        Assert.True(autorot.PrepareOwnedBossModSettings("VBM", "account", "character", new CharacterConfig()));
        cleanup.CaptureIfMissing("account", "character", "test");
        native.AiEnabled = !enabled;
        var result = cleanup.Cleanup(new CharacterConfig(), "account", "character", "test");
        Assert.Equal(enabled, native.AiEnabled);
        Assert.Contains(enabled ? "/vbmai on" : "/vbmai off", result.Commands);
    }

    [Fact]
    public void QuestingVbmPauseDisablesOwnedAiAndAllRuntimePresetsWithExactReadback()
    {
        var native = new NativeBossModProvider("VBM", "Original|Other|VBM Multibox")
            { AiEnabled = true, EmulateVbmMultibox = true };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("VBM", "account", "character", new CharacterConfig()));
        Assert.True(service.PauseOwnedVbm(native.SendCommand));
        Assert.False(native.AiEnabled);
        Assert.True(native.ForceDisabled);
        Assert.Empty(native.Active);
        Assert.Equal(new[] { "/vbmai off", "BossMod.Presets.SetForceDisabled" }, native.Writes);
        native.Writes.Clear();
        Assert.True(service.PauseOwnedVbm(native.SendCommand));
        Assert.Empty(native.Writes);
        Assert.True(service.CanResumeOwnedVbm());
        Assert.True(service.ApplyBossModPreset("VBM", "Next"));
        Assert.True(service.SendBossModAiCommand("/vbmai on", native.SendCommand));
        Assert.Equal(new[] { "Next", "VBM Multibox" }, native.Active);
        Assert.True(native.AiEnabled);
        service.ReleaseOwnedBossModSettings(turnEverythingOff: false);
        Assert.Equal(new[] { "Original", "Other", "VBM Multibox" }, native.Active);
    }

    [Theory]
    [InlineData("OFF", false)]
    [InlineData("ON", false)]
    [InlineData("unavailable", false)]
    [InlineData("OFF", true)]
    [InlineData("ON", true)]
    [InlineData("unavailable", true)]
    [InlineData("OFF-reentry", false)]
    public void WrathDutyOnlyReadbackIsOneShotAndCannotReclaimConsumedStopOwnership(
        string observation, bool pendingNativePause)
    {
        var getterReentry = observation == "OFF-reentry";
        if (getterReentry) observation = "OFF";
        var native = new NativeBossModProvider("BMR", "Original") { Loaded = getterReentry };
        var wrathEnabled = true;
        var readbacks = 0;
        var commands = new List<string>();
        var ignoreNativeStop = pendingNativePause;
        Action? onReadback = null;
        var newerStatus = string.Empty;
        var newerPreset = string.Empty;
        object? newerApplied = null;
        var pluginInterface = DispatchProxy.Create<IDalamudPluginInterface, QuestionableTestProxy>();
        ((QuestionableTestProxy)(object)pluginInterface).Handler = (method, args) =>
        {
            if (method.Name != "GetIpcSubscriber" || (string)args![0]! != "WrathCombo.GetAutoRotationState")
                return method.Invoke(native.Interface, args);
            var subscriber = DispatchProxy.Create(method.ReturnType, typeof(QuestionableTestProxy));
            ((QuestionableTestProxy)subscriber).Handler = (call, _) =>
            {
                Assert.Equal("InvokeFunc", call.Name);
                readbacks++;
                if (observation == "unavailable")
                    throw new InvalidOperationException("WRATH getter unavailable");
                var reported = wrathEnabled;
                onReadback?.Invoke();
                return reported;
            };
            return subscriber;
        };
        using var service = new AutorotIpcService(pluginInterface, native.Log);
        using var runtime = new QuestingCombatRuntime(service, pluginInterface, native.Log, 3,
            captureCommands: true, commandSender: command =>
            {
                commands.Add(command);
                if (command == "/wrath auto on") wrathEnabled = true;
                if (command == "/wrath auto off" && observation == "OFF") wrathEnabled = false;
                if (command == "/bmrai off" && ignoreNativeStop) return true;
                return native.SendCommand(command);
            });
        runtime.StopActivity();
        runtime.Profile.ActivationMode = FrenRiderActivationMode.AlwaysOn;
        runtime.Profile.AutoRotationType = "none";
        Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.True(runtime.Combat.WrathAutoActive);
        Assert.Equal(3, runtime.CombatField("lastActivePluginIdx"));
        Assert.NotNull(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.Equal(0, readbacks);
        if (getterReentry)
            onReadback = () =>
            {
                runtime.Profile.ActivationMode = FrenRiderActivationMode.AlwaysOn;
                runtime.Profile.AutoRotationType = "Next";
                Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
                newerStatus = runtime.Combat.StateDetail;
                newerPreset = runtime.Combat.ActivePreset;
                newerApplied = runtime.CombatField("lastAppliedCombatSettings");
                Assert.Equal("Next", newerPreset);
                Assert.NotNull(newerApplied);
            };

        if (pendingNativePause)
        {
            native.Loaded = true;
            native.AiEnabled = true;
            native.RejectRuntimeWrite = true;
            runtime.Profile.RotationPlugin = 0;
            runtime.Profile.BossModAI = 0;
            Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", runtime.Profile));
        }
        runtime.Profile.ActivationMode = FrenRiderActivationMode.DutyOnly;
        var saved = JsonSerializer.Serialize(runtime.Profile);
        commands.Clear();
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.Single(commands, command => command == "/wrath auto off");
        Assert.Equal(1, readbacks);
        if (getterReentry)
        {
            Assert.True(wrathEnabled);
            Assert.True(runtime.Combat.WrathAutoActive);
            Assert.Equal(CombatState.InCombat, runtime.Combat.State);
            Assert.Equal(newerStatus, runtime.Combat.StateDetail);
            Assert.Equal(newerPreset, runtime.Combat.ActivePreset);
            Assert.Same(newerApplied, runtime.CombatField("lastAppliedCombatSettings"));
            Assert.Equal(3, runtime.CombatField("lastActivePluginIdx"));
            Assert.Contains("/wrath auto on", commands);
            commands.Clear();
            runtime.Combat.RefreshDutyOnlyCombatHold();
            Assert.Equal(newerStatus, runtime.Combat.StateDetail);
            Assert.Equal(newerPreset, runtime.Combat.ActivePreset);
            Assert.Same(newerApplied, runtime.CombatField("lastAppliedCombatSettings"));
            Assert.True(runtime.Combat.WrathAutoActive);
            Assert.Equal(3, runtime.CombatField("lastActivePluginIdx"));
            Assert.Equal(1, readbacks);
            Assert.DoesNotContain("/wrath auto off", commands);
            return;
        }
        Assert.Equal(observation != "OFF", wrathEnabled);
        Assert.Equal(-1, runtime.CombatField("lastActivePluginIdx"));
        Assert.Equal(string.Empty, runtime.CombatField("dutyOnlyHeldProvider"));
        Assert.False(runtime.Combat.WrathAutoActive);
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.Equal(!pendingNativePause, runtime.CombatField("dutyOnlyRotationHeld"));
        var expected = observation == "unavailable"
            ? "; WRATH state after that request is unknown"
            : $"; WRATH reported auto-rotation {observation} after that request";
        Assert.EndsWith(expected, runtime.Combat.StateDetail);
        if (observation != "OFF")
            Assert.DoesNotContain("reported auto-rotation OFF", runtime.Combat.StateDetail);
        var firstStatus = runtime.Combat.StateDetail;

        // A newer manual ON is not authority to repeat our consumed stop.
        wrathEnabled = true;
        commands.Clear();
        runtime.Combat.RefreshDutyOnlyCombatHold();
        runtime.Combat.Update();
        Assert.True(wrathEnabled);
        Assert.Equal(1, readbacks);
        Assert.DoesNotContain("/wrath auto off", commands);
        if (pendingNativePause)
        {
            Assert.DoesNotContain("WRATH", runtime.Combat.StateDetail); // A later native-only status replaces the old observation.
            native.RejectRuntimeWrite = false;
            ignoreNativeStop = false;
            runtime.Combat.RefreshDutyOnlyCombatHold();
            Assert.Equal(true, runtime.CombatField("dutyOnlyRotationHeld"));
        }
        else
            Assert.Equal(firstStatus, runtime.Combat.StateDetail); // "reported ... after that request" is historical.

        runtime.Combat.RefreshDutyOnlyCombatHold();
        runtime.Combat.Update();
        Assert.True(wrathEnabled);
        Assert.Equal(1, readbacks);
        Assert.DoesNotContain("/wrath auto off", commands);
        Assert.Equal(-1, runtime.CombatField("lastActivePluginIdx"));
        Assert.Equal(string.Empty, runtime.CombatField("dutyOnlyHeldProvider"));
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Theory]
    [InlineData("BossModReborn", true)]
    [InlineData("BossModReborn", false)]
    [InlineData("GodMod", true)]
    [InlineData("GodMod", false)]
    public void DutyOnlyPauseRequiresObservedStopResumesAndPreservesNewerOwners(string internalName, bool ignoreStop)
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: internalName)
            { AiEnabled = true, RejectRuntimeWrite = !ignoreStop };
        using var service = native.CreateService();
        var off = internalName == "GodMod" ? "/gmai off" : "/bmrai off";
        var wrathEnabled = true;
        var rejectWrathStart = true;
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, internalName == "GodMod" ? 5 : 0,
            commandSender: command =>
            {
                if (command == "/wrath auto off") wrathEnabled = false;
                if (rejectWrathStart)
                {
                    native.Writes.Add(command);
                    return command != "/wrath auto on";
                }
                if (!ignoreStop || command != off) return native.SendCommand(command);
                native.Writes.Add(command);
                return true; // Accepted without changing the observed host state.
            });
        runtime.StopActivity();
        runtime.Profile.ActivationMode = FrenRiderActivationMode.AlwaysOn;
        var provider = runtime.Profile.RotationPlugin;
        var preset = runtime.Profile.AutoRotationType;
        native.Loaded = false; // Reuse the existing non-BossMod/no-preset activation path.
        runtime.Profile.RotationPlugin = 3;
        runtime.Profile.AutoRotationType = "none";
        Assert.Equal(false, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.Contains("/wrath auto on", native.Writes); // The rejected dispatch was reached.
        Assert.False(runtime.Combat.WrathAutoActive);
        Assert.Equal(-1, runtime.CombatField("lastActivePluginIdx"));
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        native.Writes.Clear();
        runtime.Call("ApplyPassiveRotationSettings", runtime.Profile, "rejected WRATH start");
        Assert.Contains("/wrath auto on", native.Writes);
        Assert.False(runtime.Combat.WrathAutoActive);
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));

        runtime.Profile.ActivationMode = FrenRiderActivationMode.DutyOnly;
        native.Writes.Clear();
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.True(wrathEnabled); // Failed startup did not adopt or stop manual WRATH.
        Assert.Empty(native.Writes);
        rejectWrathStart = false;
        native.Loaded = true;
        runtime.Profile.AutoRotationType = preset;
        runtime.Profile.BossModAI = 0;
        runtime.Profile.RotationPlugin = provider;
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.Combat.RefreshDutyOnlyCombatHold();
        runtime.Conditions.Clear();
        Assert.True(service.PrepareOwnedBossModSettings(internalName == "GodMod" ? "GodMod" : "BMR", "account", "character", runtime.Profile));

        // Seed an accepted WRATH start record; this is not backend-state readback.
        runtime.Profile.RotationPlugin = 3;
        runtime.SetCombatField("lastAppliedCombatSettings", runtime.Call("CaptureCombatSettings", runtime.Profile)!);
        runtime.SetCombatField("lastActivePluginIdx", 3);
        runtime.SetCombatField("wrathAutoActive", true);
        runtime.Profile.RotationPlugin = provider;
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.Equal(false, runtime.CombatField("dutyOnlyRotationHeld"));
        Assert.Equal(ignoreStop, native.AiEnabled);
        Assert.Contains(off, native.Writes);
        Assert.False(wrathEnabled);
        Assert.Single(native.Writes.Where(command => command == "/wrath auto off"));
        Assert.Equal(-1, runtime.CombatField("lastActivePluginIdx"));
        Assert.Equal(string.Empty, runtime.CombatField("dutyOnlyHeldProvider"));

        wrathEnabled = true; // A newer foreign/manual activation after our accepted stop.
        runtime.Profile.RotationPlugin = 3;
        native.Writes.Clear();
        // Keep the independent native identity fence on its original host.
        runtime.Call("HoldDutyOnlyRotation", runtime.Profile);
        Assert.True(wrathEnabled);
        Assert.DoesNotContain("/wrath auto off", native.Writes);
        runtime.Profile.RotationPlugin = provider;

        ignoreStop = false;
        native.RejectRuntimeWrite = false;
        native.Writes.Clear();
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.Equal(true, runtime.CombatField("dutyOnlyRotationHeld"));
        Assert.False(native.AiEnabled);
        Assert.True(native.ForceDisabled);
        Assert.Empty(native.Active);
        native.Writes.Clear();
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.Empty(native.Writes);
        runtime.Profile.RotationPlugin = 3;
        runtime.Call("HoldDutyOnlyRotation", runtime.Profile);
        runtime.Call("HoldDutyOnlyRotation", runtime.Profile);
        Assert.True(wrathEnabled);
        Assert.Empty(native.Writes);
        runtime.Profile.RotationPlugin = provider;

        var follow = (FollowService)RuntimeHelpers.GetUninitializedObject(typeof(FollowService));
        var fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(FollowService).GetField("plugin", fields)!.SetValue(follow,
            typeof(CombatService).GetField("plugin", fields)!.GetValue(runtime.Combat));
        typeof(FollowService).GetField("bossModFollowActive", fields)!.SetValue(follow, true);
        typeof(FollowService).GetMethod("EnsureBossModFollow", fields)!.Invoke(follow, [runtime.Profile, null]);
        Assert.Equal(false, typeof(FollowService).GetField("bossModFollowActive", fields)!.GetValue(follow));
        Assert.Empty(native.Writes);

        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.True(native.AiEnabled);
        Assert.Contains(off[..^3] + "on", native.Writes);

        native.Active = ["External"];
        native.Writes.Clear();
        runtime.Conditions.Clear();
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.Equal(false, runtime.CombatField("dutyOnlyRotationHeld"));
        Assert.True(native.AiEnabled);
        Assert.Equal(new[] { "External" }, native.Active);
        Assert.Empty(native.Writes);
    }

    [Theory]
    [InlineData("BMR", "BossModReborn", 0, 0, "/bmrai")]
    [InlineData("BMR", "GodMod", 5, 1, "/gmai")]
    [InlineData("VBM", "BossMod", 1, 0, "/vbmai")]
    [InlineData("VBM", "BossMod", 1, 1, "/vbmai")]
    public void BossModFollowUsesSelectedFamilyForStartReuseSettingsAndStop(string shape, string internalName,
        int provider, int combatMode, string prefix)
    {
        var native = new NativeBossModProvider(shape, "Original", internalName: internalName) { AiEnabled = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, provider);
        runtime.Profile.BossModAI = 0;
        runtime.Profile.FollowInCombat = combatMode;
        var follow = runtime.CreateFollow(native.SendCommand);
        var fren = new FrenTracker.FrenState { Name = "Fixture Target" };
        var mode = combatMode == 0 ? "off" : "on";

        runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);
        Assert.Equal(new[] { $"{prefix} follow Fixture Target", $"{prefix} followoutofcombat on",
            $"{prefix} followcombat {mode}", $"{prefix} followmodule {mode}" }, native.Writes);
        native.Writes.Clear();
        runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);
        Assert.Empty(native.Writes);

        runtime.CallFollow(follow, "StopBossModFollow");
        Assert.Equal(new[] { $"{prefix} followoutofcombat off", $"{prefix} followcombat off",
            $"{prefix} followmodule off" }, native.Writes);
    }

    [Theory]
    [InlineData("BMR", "GodMod", 5, "VBM", "BossMod", 1, "/vbmai")]
    [InlineData("VBM", "BossMod", 1, "BMR", "GodMod", 5, "/gmai")]
    public void BossModFollowProviderSwitchStartsTheNewHostWithoutStoppingItAsTheOldHost(
        string oldShape, string oldName, int oldProvider, string newShape, string newName, int newProvider, string prefix)
    {
        var original = new NativeBossModProvider(oldShape, "Original", internalName: oldName) { AiEnabled = true };
        var replacement = new NativeBossModProvider(newShape, "Original", internalName: newName) { AiEnabled = true };
        var commandTarget = original;
        using var service = original.CreateService();
        using var runtime = new QuestingCombatRuntime(service, original.Interface, original.Log, oldProvider);
        runtime.Profile.BossModAI = 0;
        runtime.Profile.FollowInCombat = 1;
        var follow = runtime.CreateFollow(command => commandTarget.SendCommand(command));
        var fren = new FrenTracker.FrenState { Name = "Fixture Target" };
        runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);
        original.Writes.Clear();

        original.InstalledPluginsOverride = [replacement.Exposed];
        commandTarget = replacement;
        runtime.Profile.RotationPlugin = newProvider;
        runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);

        Assert.Empty(original.Writes);
        Assert.Equal(new[] { $"{prefix} follow Fixture Target", $"{prefix} followoutofcombat on",
            $"{prefix} followcombat on", $"{prefix} followmodule on" }, replacement.Writes);
    }

    [Fact]
    public void BossModFollowMissingNewProviderStopsOnlyTheCapturedOriginalHost()
    {
        var native = new NativeBossModProvider("BMR", "Original") { AiEnabled = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 0);
        runtime.Profile.BossModAI = 0;
        var follow = runtime.CreateFollow(native.SendCommand);
        var fren = new FrenTracker.FrenState { Name = "Fixture Target" };
        runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);
        native.Writes.Clear();

        runtime.Profile.RotationPlugin = 5;
        runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);

        Assert.Equal(new[] { "/bmrai followoutofcombat off", "/bmrai followcombat off", "/bmrai followmodule off" }, native.Writes);
        Assert.Contains("GodMod", follow.StateDetail);
    }

    [Theory]
    [InlineData("BMR", "GodMod", 5, "/gmai", false)]
    [InlineData("BMR", "GodMod", 5, "/gmai", true)]
    [InlineData("VBM", "BossMod", 1, "/vbmai", false)]
    [InlineData("VBM", "BossMod", 1, "/vbmai", true)]
    public void BossModFollowReloadDoesNotReuseTheDepartedSessionOrSendItsStopToTheReplacement(
        string shape, string internalName, int provider, string prefix, bool stopOnly)
    {
        var native = new NativeBossModProvider(shape, "Original", internalName: internalName) { AiEnabled = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, provider);
        runtime.Profile.BossModAI = 0;
        runtime.Profile.FollowInCombat = 1;
        var follow = runtime.CreateFollow(native.SendCommand);
        var fren = new FrenTracker.FrenState { Name = "Fixture Target" };
        runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);
        native.Reload();
        native.Writes.Clear();

        if (stopOnly)
        {
            runtime.CallFollow(follow, "StopBossModFollow");
            Assert.Empty(native.Writes);
            Assert.Contains("session changed", follow.StateDetail);
        }
        else
        {
            runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);
            Assert.Equal(new[] { $"{prefix} follow Fixture Target", $"{prefix} followoutofcombat on",
                $"{prefix} followcombat on", $"{prefix} followmodule on" }, native.Writes);
        }
    }

    [Theory]
    [InlineData("BMR", "GodMod", 5, "/gmai", false)]
    [InlineData("BMR", "GodMod", 5, "/gmai", true)]
    [InlineData("VBM", "BossMod", 1, "/vbmai", false)]
    [InlineData("VBM", "BossMod", 1, "/vbmai", true)]
    public void BossModFollowRechecksTheCapturedInstanceBeforeEverySetupOrStopCommand(
        string shape, string internalName, int provider, string prefix, bool duringStop)
    {
        var native = new NativeBossModProvider(shape, "Original", internalName: internalName) { AiEnabled = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, provider);
        runtime.Profile.BossModAI = 0;
        var reloadAfterCommand = !duringStop;
        var follow = runtime.CreateFollow(command =>
        {
            var sent = native.SendCommand(command);
            if (reloadAfterCommand) native.Reload();
            return sent;
        });
        var fren = new FrenTracker.FrenState { Name = "Fixture Target" };
        runtime.CallFollow(follow, "EnsureBossModFollow", runtime.Profile, fren);
        if (duringStop)
        {
            native.Writes.Clear();
            reloadAfterCommand = true;
            runtime.CallFollow(follow, "StopBossModFollow");
        }

        Assert.Equal(new[] { duringStop ? $"{prefix} followoutofcombat off" : $"{prefix} follow Fixture Target" }, native.Writes);
        Assert.Contains("session changed", follow.StateDetail);
    }

    [Fact]
    public void QuestingVbmPausePreservesNewerAiRuntimeAndDepartedProviders()
    {
        var native = new NativeBossModProvider("VBM", "Original") { AiEnabled = true };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings("VBM", "account", "character", new CharacterConfig()));
        Assert.True(service.PauseOwnedVbm(native.SendCommand));
        native.AiEnabled = true;
        native.Writes.Clear();
        Assert.False(service.PauseOwnedVbm(native.SendCommand));
        Assert.False(service.CanResumeOwnedVbm());
        Assert.Empty(native.Writes);
        native.AiEnabled = false;
        native.ForceDisabled = false;
        native.Active = ["External"];
        Assert.False(service.PauseOwnedVbm(native.SendCommand));
        Assert.False(service.CanResumeOwnedVbm());
        Assert.Empty(native.Writes);
        native.Reload();
        Assert.False(service.PauseOwnedVbm(native.SendCommand));
        Assert.Empty(native.Writes);
    }

    [Theory]
    [InlineData("BMR")]
    [InlineData("VBM")]
    public void QuestingVbmPauseNeverTouchesBmrAndRejectsUnconfirmedRuntimeWrites(string provider)
    {
        var native = new NativeBossModProvider(provider, "Original") { AiEnabled = true, RejectRuntimeWrite = true };
        using var service = native.CreateService();
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", new CharacterConfig()));
        Assert.False(service.PauseOwnedVbm(native.SendCommand));
        Assert.False(native.ForceDisabled);
        Assert.Equal(new[] { "Original" }, native.Active);
        if (provider == "BMR")
        {
            Assert.True(native.AiEnabled);
            Assert.Empty(native.Writes);
        }
        else Assert.Equal(new[] { "/vbmai off", "BossMod.Presets.SetForceDisabled" }, native.Writes);
    }

    [Theory]
    [InlineData("enable")]
    [InlineData("update")]
    [InlineData("activation")]
    [InlineData("passive")]
    [InlineData("preset selection")]
    [InlineData("follow startup")]
    [InlineData("mount restoration")]
    [InlineData("zone transition")]
    [InlineData("pending refresh")]
    [InlineData("preset write")]
    [InlineData("AI setting")]
    public void QuestingCombatRoutesKeepOwnedVbmRuntimePaused(string route)
    {
        var native = new NativeBossModProvider("VBM", "Original|Movement") { AiEnabled = false };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 1);
        var saved = JsonSerializer.Serialize(runtime.Profile);
        switch (route)
        {
            case "enable": Assert.False(runtime.Combat.PrepareForEnableCombatSetup()); break;
            case "update": runtime.Combat.Update(); break;
            case "activation": runtime.Call("ActivateRotation", runtime.Profile, true); break;
            case "passive": runtime.Call("ApplyPassiveRotationSettings", runtime.Profile, "test"); break;
            case "preset selection": runtime.Combat.ApplyPresetSelection("test"); break;
            case "follow startup": runtime.Combat.ApplyBossModFollowStartupDefaults(); break;
            case "mount restoration":
                runtime.SetCombatField("mountedRotationSuppressed", true);
                runtime.Call("RestoreMountedRotationLifecycle", runtime.Profile, false, false, "test", true);
                break;
            case "zone transition": runtime.Call("HandleZoneTransition", runtime.Profile, false, false); break;
            case "pending refresh":
                runtime.SetCombatField("pendingCombatSettingsRefreshMs", 1L);
                runtime.Call("TryApplyPendingCombatSettingsRefresh", runtime.Profile, long.MaxValue, false, false);
                break;
            case "preset write": Assert.Equal(false, runtime.Call("ApplyBossModPreset", "VBM", "Next", "test", false)); break;
            case "AI setting": Assert.Equal(false, runtime.Call("ApplyConfiguredBossModAiState", runtime.Profile, "VBM", "test")); break;
        }
        Assert.False(native.AiEnabled);
        Assert.True(native.ForceDisabled);
        Assert.Empty(native.Active);
        Assert.Equal(new[] { "BossMod.Presets.SetForceDisabled" }, native.Writes);
        Assert.Equal("Questing idle; VBM paused", runtime.Combat.StateDetail);
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdsApproachYieldsGodModAfterCombatWithoutOverwritingAnotherPreset(bool externalPreset)
    {
        const string preset = "Next";
        var native = new NativeBossModProvider("BMR", "Original", internalName: "GodMod");
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 5, commandSender: native.SendCommand);
        runtime.StopActivity();
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.Profile.BossModAI = 0;
        typeof(AdsIntegrationService).GetProperty(nameof(AdsIntegrationService.IsControllingDuty))!
            .SetValue(runtime.Host.AdsIntegrationService, true);
        Assert.True(service.PrepareOwnedBossModSettings("GodMod", "account", "character", runtime.Profile));
        Assert.True(service.ApplyBossModPreset("GodMod", preset));
        Assert.True(service.SendBossModAiCommand("/gmai on", native.SendCommand));
        Assert.True(service.ApplyBossModPreset("GodMod", preset));
        native.Active = externalPreset ? ["External"] : [];
        native.Writes.Clear();
        Assert.False(service.CanResumeOwnedBossModAi());

        Assert.Equal(!externalPreset, runtime.Call("ApplyConfiguredBossModAiState", runtime.Profile, "GodMod", "ADS movement handoff"));

        Assert.Equal(externalPreset, native.AiEnabled);
        Assert.Equal(externalPreset ? ["External"] : new[] { preset }, native.Active);
        if (externalPreset) Assert.Empty(native.Writes);
        else Assert.Contains("/gmai off", native.Writes);
    }

    [Theory]
    [InlineData("BMR", 0)]
    [InlineData("VBM", 1)]
    [InlineData("GodMod", 5)]
    public void DutyOnlyTransitionPausesOwnedAiAndRotationAndRetainsSettingsForCleanup(string provider, int index)
    {
        var native = new NativeBossModProvider(provider == "GodMod" ? "BMR" : provider, "Original",
            internalName: provider == "GodMod" ? "GodMod" : null) { AiEnabled = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, index,
            commandSender: native.SendCommand);
        runtime.StopActivity();
        runtime.InstallActivationCollaborators(native.SendCommand);
        runtime.Profile.ActivationMode = FrenRiderActivationMode.DutyOnly;
        runtime.Profile.BossModAI = 0;
        runtime.Combat.Update();
        runtime.Combat.Update();
        Assert.Empty(native.Writes); // A cold outside-duty update does not own or stop another runtime.
        Assert.True(native.AiEnabled);
        Assert.Equal(new[] { "Original" }, native.Active);

        var cleanup = new ExternalAutomationCleanupService(new NativeCommandSender(native),
            new BossModExternalAutomationSnapshotProvider(native.Interface, native.Log), autorotIpcService: service);
        cleanup.CaptureIfMissing("account", "character", "test");
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.RefreshActivation();
        Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.True(native.AiEnabled);
        Assert.False(native.ForceDisabled);
        Assert.True(service.CanResumeOwnedBossModAi(), service.LastStatus);
        Assert.Equal(index, runtime.CombatField("lastActivePluginIdx"));
        Assert.NotNull(runtime.CombatField("lastAppliedCombatSettings"));
        var selector = native.Selector;
        var distance = native.Distance;
        native.Writes.Clear();

        runtime.Conditions.Clear();
        runtime.RefreshActivation();
        runtime.RefreshActivation();
        Assert.Equal("Owned rotation stop request accepted outside duties", runtime.Combat.StateDetail);
        Assert.True(runtime.Profile.Enabled);
        Assert.False(native.AiEnabled);
        Assert.True(native.ForceDisabled);
        Assert.Empty(native.Active);
        Assert.Equal(selector, native.Selector);
        Assert.Equal(distance, native.Distance);
        var off = provider == "VBM" ? "/vbmai off" : provider == "GodMod" ? "/gmai off" : "/bmrai off";
        Assert.Equal(new[] { off, "BossMod.Presets.SetForceDisabled" }, native.Writes);
        // The same owned baseline remains available for normal master-Off cleanup.
        cleanup.Cleanup(runtime.Profile, "account", "character", "test");
        Assert.Equal(new[] { "Original" }, native.Active);
        Assert.False(native.ForceDisabled);
        Assert.True(native.AiEnabled);
    }

    [Theory]
    [InlineData("BMR", "passive - tank", false)]
    [InlineData("VBM", "Other|passive - tank|Original", false)]
    [InlineData("VBM", "", true)]
    public void PackagedRefreshOverwritesAllSixShippedNamesAndPreservesCustomNamesAndRuntime(
        string provider, string active, bool disabled)
    {
        var native = new NativeBossModProvider(provider, active, disabled);
        var packaged = ReadPackagedPresets();
        foreach (var name in packaged.Keys)
            native.PresetDefinitions[name] = JsonSerializer.Serialize(new { Name = name, UserEdited = true });
        native.PresetDefinitions["Custom movement"] = "{\"Name\":\"Custom movement\",\"UserEdited\":true}";
        using var service = native.CreateService();

        Assert.True(service.CreatePresets(force: true, rotationProvider: provider));

        Assert.Equal(6, native.PresetCreates);
        foreach (var (name, json) in packaged)
            Assert.Equal(json, native.PresetDefinitions[name]);
        Assert.Equal("{\"Name\":\"Custom movement\",\"UserEdited\":true}", native.PresetDefinitions["Custom movement"]);
        Assert.Equal(active.Length == 0 ? [] : active.Split('|'), native.Active);
        Assert.Equal(disabled, native.ForceDisabled);
        Assert.DoesNotContain(native.Writes, write => write.StartsWith("BossMod.Presets.Delete", StringComparison.Ordinal));
        Assert.Contains("acknowledged", service.LastStatus);
    }

    [Fact]
    public void RejectedPackagedOverwriteRetainsTheEditedDefinitionAndActiveSelection()
    {
        var native = new NativeBossModProvider("BMR", "passive - tank") { RejectPresetWrite = true };
        const string edited = "{\"Name\":\"passive - tank\",\"UserEdited\":true}";
        native.PresetDefinitions["passive - tank"] = edited;
        using var service = native.CreateService();

        Assert.False(service.CreatePresets(force: true, rotationProvider: "BMR"));

        Assert.Equal(edited, native.PresetDefinitions["passive - tank"]);
        Assert.Equal(new[] { "passive - tank" }, native.Active);
        Assert.DoesNotContain(native.Writes, write => write.StartsWith("BossMod.Presets.Delete", StringComparison.Ordinal));
        Assert.DoesNotContain("acknowledged", service.LastStatus);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("Preset already exists", false)]
    public void LegacyPresetCreationCountsOnlyAnEmptySuccessResponse(string response, bool expected)
    {
        var native = new NativeBossModProvider("BMR", "Original")
        { ModernPresetCreateUnavailable = true, LegacyPresetCreateResult = response };
        using var service = native.CreateService();
        Assert.Equal(expected, service.CreatePresets(force: true, rotationProvider: "BMR"));
    }

    [Fact]
    public void RefreshRestoresTheCompleteUnownedVbmSelectionAfterLegacyRemoval()
    {
        var native = new NativeBossModProvider("VBM", "Other|passive - tank|Original")
        { ModernPresetCreateUnavailable = true, LegacyPresetCreateResult = "" };
        native.PresetWriteCallback = name => native.Active.RemoveAll(active => active == name);
        using var service = native.CreateService();

        Assert.True(service.CreatePresets(force: true, rotationProvider: "VBM"));

        Assert.Equal(new[] { "Other", "passive - tank", "Original" }, native.Active);
        Assert.False(native.ForceDisabled);
    }

    [Fact]
    public void RefreshRetainsAnUnrelatedRuntimeChangeInsteadOfRestoringOverAnotherOwner()
    {
        var native = new NativeBossModProvider("BMR", "Original");
        native.PresetWriteCallback = _ => native.Active = ["External"];
        using var service = native.CreateService();

        Assert.False(service.CreatePresets(force: true, rotationProvider: "BMR"));

        Assert.Equal(new[] { "External" }, native.Active);
        Assert.DoesNotContain(native.Writes, write => write.StartsWith("BossMod.Presets.SetActive", StringComparison.Ordinal));
    }

    [Fact]
    public void ModernRefreshRetainsAnotherOwnersClearOfAShippedActivePreset()
    {
        var native = new NativeBossModProvider("BMR", "passive - tank");
        native.PresetWriteCallback = _ => native.Active.Clear();
        using var service = native.CreateService();

        Assert.False(service.CreatePresets(force: true, rotationProvider: "BMR"));

        Assert.Empty(native.Active);
        Assert.DoesNotContain(native.Writes, write => write.StartsWith("BossMod.Presets.SetActive", StringComparison.Ordinal));
    }

    [Fact]
    public void RejectedPresetSelectionReturnsFalseWithoutClaimingAnActivePreset()
    {
        var native = new NativeBossModProvider("BMR", "Original") { RejectRuntimeWrite = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 0);
        runtime.SetCombatField("lastAppliedCombatSettings", runtime.Call("CaptureCombatSettings", runtime.Profile)!);

        Assert.Equal(false, runtime.Call("ApplyBossModPreset", "BMR", "Next", "test", false));

        Assert.Null(runtime.CombatField("pendingCombatSettings"));
        Assert.Empty(runtime.Combat.ActivePreset);
        native.RejectRuntimeWrite = false;
        Assert.Equal(true, runtime.Call("ApplyBossModPreset", "BMR", "Next", "test", false));
        Assert.Equal("Next", runtime.Combat.ActivePreset);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void AlternativeRotationWithNoNativeProviderDoesNotStart(int provider, bool passive)
    {
        var native = new NativeBossModProvider("BMR", "Original")
        { Loaded = false, AcceptDaedalusCommands = provider == 4 };
        var rsr = provider == 2 ? new NativeRsrProvider() : null;
        using var service = rsr?.CreateService() ?? native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, rsr?.Interface ?? native.Interface, native.Log, provider, captureCommands: true);
        runtime.StopActivity();
        runtime.Profile.AutoRotationType = "none";
        runtime.Profile.DaedalusTargetMode = DaedalusTargetMode.None;
        if (passive)
            runtime.Call("ApplyPassiveRotationSettings", runtime.Profile, "test");
        else
            runtime.Call("ActivateRotation", runtime.Profile, true);
        Assert.DoesNotContain("/wrath auto on", runtime.Commands);
        if (rsr is not null) Assert.Equal(AutorotIpcService.RsrStateCommandType.Off, rsr.Mode);
        if (rsr is null) Assert.DoesNotContain(AutorotIpcService.DaedalusSetEnabledChannel + " True", native.Writes);
    }

    [Theory]
    [InlineData(2, "cold")]
    [InlineData(2, "same")]
    [InlineData(2, "profile")]
    [InlineData(2, "provider")]
    [InlineData(2, "clear")]
    [InlineData(2, "vbm-pause")]
    [InlineData(2, "vbm-defer")]
    [InlineData(2, "lease-ended")]
    [InlineData(2, "lease-new-owner")]
    [InlineData(2, "pending-stop")]
    [InlineData(4, "cold")]
    [InlineData(4, "same")]
    [InlineData(4, "profile")]
    [InlineData(4, "provider")]
    [InlineData(4, "clear")]
    [InlineData(4, "vbm-pause")]
    [InlineData(4, "vbm-defer")]
    [InlineData(4, "lease-ended")]
    [InlineData(4, "lease-new-owner")]
    [InlineData(4, "pending-stop")]
    public void PassiveSettingsAndRejectedMainStartsCannotPromoteConfigurationCachesToOwners(
        int provider, string prior)
    {
        var native = new NativeBossModProvider("BMR", "Original") { Loaded = false };
        var rsr = provider == 2 ? new NativeRsrProvider() : null;
        using var service = rsr?.CreateService() ?? native.CreateService();
        var commands = new List<string>();
        var rejectCommands = false;
        using var runtime = new QuestingCombatRuntime(service, rsr?.Interface ?? native.Interface,
            native.Log, provider, captureCommands: true, commandSender: command =>
            {
                commands.Add(command);
                return !rejectCommands;
            });
        if (prior != "vbm-pause") runtime.StopActivity();
        runtime.Profile.AutoRotationType = "none";
        runtime.Profile.DaedalusTargetMode = DaedalusTargetMode.None;
        runtime.Profile.ActivationMode = FrenRiderActivationMode.AlwaysOn;

        void AllowRequests(bool allow)
        {
            if (rsr is not null) rsr.ModeUnavailable = !allow;
            native.AcceptDaedalusCommands = allow;
        }
        bool RequestManualChoice() => rsr is not null
            ? service.TrySetRsrMode(AutorotIpcService.RsrStateCommandType.Manual)
            : service.TrySetDaedalusEnabled(true);

        AllowRequests(true);
        Assert.True(RequestManualChoice());
        object? accepted = null;
        if (prior != "cold")
        {
            if (prior == "provider") runtime.Profile.RotationPlugin = 3;
            Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
            accepted = runtime.CombatField("lastAppliedCombatSettings");
            Assert.NotNull(accepted);
            Assert.Equal(prior == "provider" ? 3 : provider, runtime.CombatField("lastActivePluginIdx"));
            runtime.Profile.RotationPlugin = provider;
            if (prior == "profile") runtime.Profile = runtime.Profile.Clone();
            if (prior is "vbm-pause" or "vbm-defer")
            {
                Assert.True(runtime.Combat.ReleaseQuestingRsrAggroForDeparture("selected VBM"));
                runtime.Profile.RotationPlugin = 1;
                if (prior == "vbm-pause")
                    Assert.Equal(true, runtime.Call("HoldQuestingVbm", runtime.Profile, "VBM"));
                else
                    runtime.Call("DeferCombatSettingsRefresh", runtime.Profile);
                runtime.StopActivity();
                runtime.Profile.RotationPlugin = provider;
            }
            if (prior == "clear")
                runtime.Combat.ClearExternalAutomationRuntimeState("normal session departure");
            if (prior is "clear" or "vbm-pause" or "vbm-defer")
            {
                Assert.Equal(-1, runtime.CombatField("lastActivePluginIdx"));
                Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
            }
            if (prior is "lease-ended" or "lease-new-owner")
            {
                var host = (Plugin)runtime.CombatField("plugin")!;
                var lease = new AdsHyperFocusLeaseCoordinator(() => DateTimeOffset.UnixEpoch,
                    () => new AdsHyperFocusEnvironment(true, true, AdsDutyCategory.Solo, true, false, false),
                    runtime.Combat.RestoreConfiguredCombatAfterAdsHyperFocusLease);
                typeof(AdsHyperFocusLeaseService).GetField("plugin", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(host.AdsHyperFocusLeaseService, host);
                typeof(AdsHyperFocusLeaseService).GetField("coordinator", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(host.AdsHyperFocusLeaseService, lease);
                Assert.True(lease.Acquire("owned-hyperfocus").Ok);
                runtime.Combat.ActivateAdsHyperFocusLease();
                Assert.True(lease.IsLeaseActive);
                Assert.NotNull(runtime.CombatField("adsHyperFocusSavedSelection"));
                Assert.Equal(2, runtime.CombatField("lastActivePluginIdx"));
                Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
                AllowRequests(false);
                Assert.Equal(false, runtime.Call("ActivateRotation", runtime.Profile, true));
                Assert.Equal(2, runtime.CombatField("lastActivePluginIdx")); // The active lease owns RSR even for a Daedalus selection.
                Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
                AllowRequests(true);
                runtime.Profile = runtime.Profile.Clone();
                if (prior == "lease-new-owner")
                {
                    Assert.Equal(true, runtime.Call("ActivateRotation", runtime.Profile, true));
                    accepted = runtime.CombatField("lastAppliedCombatSettings");
                    Assert.NotNull(accepted);
                    Assert.Equal(provider, runtime.CombatField("lastActivePluginIdx"));
                }
                Assert.True(lease.Release("owned-hyperfocus").Ok);
                Assert.False(lease.IsLeaseActive);
                Assert.Null(runtime.CombatField("adsHyperFocusSavedSelection"));
                if (prior == "lease-ended")
                {
                    Assert.Equal(2, runtime.CombatField("lastActivePluginIdx")); // Retired at ordinary admission.
                    Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
                }
                else Assert.Equal(accepted, runtime.CombatField("lastAppliedCombatSettings"));
            }
            if (prior == "pending-stop")
            {
                AllowRequests(false);
                rejectCommands = true;
                runtime.Profile.ActivationMode = FrenRiderActivationMode.DutyOnly;
                runtime.Combat.RefreshDutyOnlyCombatHold();
                Assert.Equal(provider, runtime.CombatField("lastActivePluginIdx"));
                Assert.Equal(provider == 2 ? "RSR" : "DAEDALUS", runtime.CombatField("dutyOnlyHeldProvider"));
                Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
                runtime.Profile.ActivationMode = FrenRiderActivationMode.AlwaysOn;
                runtime.Combat.RefreshDutyOnlyCombatHold();
                Assert.Equal(string.Empty, runtime.CombatField("dutyOnlyHeldProvider"));
                Assert.Equal(provider, runtime.CombatField("lastActivePluginIdx"));
                rejectCommands = false;
            }
            AllowRequests(true);
            if (prior is not ("same" or "lease-new-owner")) Assert.True(RequestManualChoice());
        }

        AllowRequests(false);
        runtime.Call("ApplyPassiveRotationSettings", runtime.Profile, "targeting-only or rejected passive start");
        var retainsOwner = prior is "same" or "lease-new-owner";
        Assert.Equal(retainsOwner ? provider : -1, runtime.CombatField("lastActivePluginIdx"));
        if (rsr is not null) Assert.NotNull(runtime.CombatField("lastAppliedCombatSettings")); // Settings cache only.
        if (retainsOwner) Assert.Equal(accepted, runtime.CombatField("lastAppliedCombatSettings"));
        if (prior == "provider") Assert.False(runtime.Combat.WrathAutoActive);

        runtime.Combat.ApplyPresetSelection("configuration-only selection");
        Assert.Equal(retainsOwner ? provider : -1, runtime.CombatField("lastActivePluginIdx"));
        var configured = runtime.CombatField("lastAppliedCombatSettings");
        Assert.Equal(false, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.Equal(retainsOwner ? provider : -1, runtime.CombatField("lastActivePluginIdx"));
        Assert.Equal(configured, runtime.CombatField("lastAppliedCombatSettings"));

        // No second passive call may clean up a false receipt before this hold.
        AllowRequests(true);
        native.Writes.Clear();
        rsr?.Modes.Clear();
        commands.Clear();
        runtime.Profile.ActivationMode = FrenRiderActivationMode.DutyOnly;
        var saved = JsonSerializer.Serialize(runtime.Profile);
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.Equal(-1, runtime.CombatField("lastActivePluginIdx"));
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        if (rsr is not null)
        {
            Assert.Equal(retainsOwner ? new[] { AutorotIpcService.RsrStateCommandType.Off }
                : Array.Empty<AutorotIpcService.RsrStateCommandType>(), rsr.Modes);
            Assert.Equal(retainsOwner ? AutorotIpcService.RsrStateCommandType.Off
                : AutorotIpcService.RsrStateCommandType.Manual, rsr.Mode);
        }
        else
            Assert.Equal(retainsOwner ? new[] { "Daedalus.SetEnabled False" } : Array.Empty<string>(), native.Writes);
        Assert.Empty(commands);

        Assert.True(RequestManualChoice());
        native.Writes.Clear();
        rsr?.Modes.Clear();
        runtime.Combat.RefreshDutyOnlyCombatHold();
        runtime.Combat.RefreshDutyOnlyCombatHold();
        Assert.Empty(native.Writes);
        if (rsr is not null)
        {
            Assert.Empty(rsr.Modes);
            Assert.Equal(AutorotIpcService.RsrStateCommandType.Manual, rsr.Mode);
        }
        Assert.Empty(commands);
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Fact]
    public void DutyDaedalusBootstrapRemainsPendingUntilItsExistingEndpointAcceptsActivation()
    {
        var native = new NativeBossModProvider("BMR", "Original") { Loaded = false };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 4, captureCommands: true);
        runtime.StopActivity();
        runtime.Profile.AutoRotationType = "none";
        runtime.Profile.DaedalusTargetMode = DaedalusTargetMode.None;
        var saved = JsonSerializer.Serialize(runtime.Profile);
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.Combat.Update();
        var authority = (DutyCombatAuthorityPolicy)runtime.CombatField("dutyCombatAuthorityPolicy")!;
        Assert.False(authority.FrenRiderBootstrapComplete);
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.DoesNotContain("Daedalus.SetEnabled True", native.Writes);

        native.AcceptDaedalusCommands = true;
        runtime.SetCombatField("lastRotationToggleMs", 0L);
        runtime.Combat.Update();
        Assert.True(authority.FrenRiderBootstrapComplete);
        runtime.Combat.Update();
        runtime.Combat.Update();
        Assert.Equal(1, native.Writes.Count(write => write == "Daedalus.SetEnabled True"));
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    private static Dictionary<string, string> ReadPackagedPresets()
        => System.IO.Directory.GetFiles(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!, "data", "bm"), "*.json")
            .ToDictionary(path =>
            {
                using var document = JsonDocument.Parse(System.IO.File.ReadAllText(path));
                return document.RootElement.GetProperty("Name").GetString()!;
            },
                System.IO.File.ReadAllText);

    private sealed record NativePreset(string Name, bool HiddenByDefault = false);
    private sealed record NativePresetDatabase(NativePreset[] AllPresets, NativePreset[] DefaultPresets, NativePreset[] UserPresets);
    private sealed record NativeRotationDatabase(NativePresetDatabase Presets);
    private sealed record NativeHost(IServiceProvider Services);
    private sealed class NativeTickServices(object tick) : IServiceProvider
    {
        public object? GetService(Type type) => type == tick.GetType() ? tick : null;
    }
    private sealed class NativeCommandSender(NativeBossModProvider native) : IExternalAutomationCommandSender
    {
        public bool TrySendCommand(string command) => native.SendCommand(command);
    }

    private sealed class NativeConfigModified
    {
        public int Notifications;
        public void Fire() => ++Notifications;
    }

    [Fact]
    public void MissingGodModDoesNotDispatchToBmrAndExplicitBmrStillWorks()
    {
        var native = new NativeBossModProvider("BMR", "Original");
        using var service = native.CreateService();
        Assert.False(service.ApplyBossModPreset("GodMod", "Next"));
        Assert.Contains("GodMod", service.LastStatus);
        Assert.False(service.CreatePresets(force: true));
        Assert.False(service.SendBossModAiCommand("/bmrai on", native.SendCommand, "GodMod"));
        Assert.False(service.SendBossModAiCommand("/bmrai follow Fixture", native.SendCommand, "GodMod"));
        Assert.False(service.SendBossModAiCommand("/gmai", native.SendCommand, "GodMod"));
        Assert.False(service.RefreshPackagedPresetsOnLoad("GodMod"));
        Assert.False(service.ReadPresetCatalog("GodMod").Readable);
        Assert.Empty(native.Writes);
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 5,
            commandSender: native.SendCommand);
        runtime.StopActivity();
        Assert.Equal(false, runtime.Call("ActivateRotation", runtime.Profile, true));
        Assert.Contains("GodMod", runtime.Combat.StateDetail);
        runtime.Profile.AutoRotationType = "none";
        runtime.Call("ApplyPassiveRotationSettings", runtime.Profile, "test");
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.Contains("GodMod", runtime.Combat.StateDetail);
        runtime.Combat.ApplyPresetSelection("test");
        Assert.Contains("GodMod", runtime.Combat.StateDetail);
        Assert.Empty(native.Writes);
        Assert.True(service.PrepareOwnedBossModSettings("BMR", "account", "character", new CharacterConfig()));
        Assert.True(service.ApplyBossModPreset("BMR", "Next"));
        Assert.Equal(new[] { "Next" }, native.Active);
    }

    [Fact]
    public void ExplicitNativeSelectionsRejectAmbiguousSharedIpcBeforeWriting()
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: "GodMod");
        var bmr = new NativeBossModProvider("BMR", "External");
        native.InstalledPluginsOverride = [native.Exposed, bmr.Exposed];
        using var service = native.CreateService();
        Assert.False(service.ApplyBossModPreset("GodMod", "Next"));
        Assert.False(service.ApplyBossModPreset("BMR", "Next"));
        Assert.Contains("ambiguous", service.LastStatus);
        Assert.Empty(native.Writes);
        Assert.Empty(bmr.Writes);
    }

    [Theory]
    [InlineData("GodMod", false, false)]
    [InlineData("GodMod", true, false)]
    [InlineData("GodMod", false, true)]
    [InlineData("BossModReborn", false, false)]
    public void ObservedOwnedDeathRestoresOnceWithoutChangingNativeDeathPolicy(string internalName,
        bool delayedNativeClear, bool combatEndClear)
    {
        var provider = internalName == "GodMod" ? "GodMod" : "BMR";
        var native = new NativeBossModProvider("BMR", "Original", internalName: internalName) { AiEnabled = true };
        using var service = native.CreateService();
        var profile = new CharacterConfig { Enabled = true, BossModAI = 0, RotationPlugin = provider == "GodMod" ? 5 : 0 };
        var selection = new CombatSettingsSnapshot(profile, provider, "Next", 0, 0, 1, 3, DaedalusTargetMode.None);
        Assert.True(service.PrepareOwnedBossModSettings(provider, "account", "character", profile));
        Assert.True(service.ApplyBossModPreset(provider, "Next"));
        Assert.False(service.ObserveOwnedDeathRecovery(selection, false, true, true, true));
        if (delayedNativeClear)
            Assert.False(service.ObserveOwnedDeathRecovery(selection, true, false, true, true));
        native.Active.Clear();
        native.ForceDisabled = true;
        Assert.False(service.ObserveOwnedDeathRecovery(selection, true, false, true, false));
        if (combatEndClear)
        {
            native.ForceDisabled = false;
            Assert.False(service.ObserveOwnedDeathRecovery(selection, true, false, true, false));
        }
        native.Writes.Clear();
        Assert.True(service.ObserveOwnedDeathRecovery(selection, false, true, true, true));
        Assert.Equal(new[] { "Next" }, native.Active);
        Assert.False(native.ForceDisabled);
        Assert.True(native.ClearPresetOnDeath);
        Assert.Equal(new[] { "BossMod.Presets.SetActive Next" }, native.Writes);
        var writes = native.Writes.ToArray();
        Assert.False(service.ObserveOwnedDeathRecovery(selection, false, true, true, true));
        Assert.Equal(writes, native.Writes);
    }

    [Theory]
    [InlineData("first-seen-dead")]
    [InlineData("unowned")]
    [InlineData("manual-off-before")]
    [InlineData("manual-force-disable-after-clear")]
    [InlineData("ai-off")]
    [InlineData("selector-changed")]
    [InlineData("manual-target-changed")]
    [InlineData("external-preset")]
    [InlineData("none")]
    [InlineData("configuration-ai-off")]
    [InlineData("profile-off")]
    [InlineData("profile-changed")]
    [InlineData("provider-changed")]
    [InlineData("held")]
    [InlineData("provider-reloaded")]
    [InlineData("native-death-policy-off")]
    [InlineData("preset-missing")]
    [InlineData("write-rejected")]
    public void DeathRecoveryPreservesNewerIntentAndNeverRetriesAnAttempt(string change)
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: "GodMod") { AiEnabled = true };
        using var service = native.CreateService();
        var profile = new CharacterConfig { Enabled = true, BossModAI = 0 };
        var selection = new CombatSettingsSnapshot(profile, "GodMod", "Next", 0, 0, 1, 3, DaedalusTargetMode.None);
        Assert.True(service.PrepareOwnedBossModSettings("GodMod", "account", "character", profile));
        if (change != "unowned") Assert.True(service.ApplyBossModPreset("GodMod", "Next"));
        if (change == "native-death-policy-off") native.ClearPresetOnDeath = false;
        if (change != "first-seen-dead")
            service.ObserveOwnedDeathRecovery(selection, false, true, true, true);
        if (change == "manual-off-before")
        {
            native.Active.Clear();
            native.ForceDisabled = true;
            service.ObserveOwnedDeathRecovery(selection, false, true, true, true);
        }
        native.Active.Clear();
        native.ForceDisabled = change != "manual-force-disable-after-clear";
        service.ObserveOwnedDeathRecovery(selection, true, false, true, false);
        switch (change)
        {
            case "manual-force-disable-after-clear": native.ForceDisabled = true; break;
            case "ai-off": native.AiEnabled = false; break;
            case "selector-changed": native.Selector = "External"; break;
            case "manual-target-changed": native.ManualTarget = !native.ManualTarget; break;
            case "external-preset": native.Active = ["External"]; native.ForceDisabled = false; break;
            case "none": selection = selection with { Preset = "none" }; break;
            case "configuration-ai-off": selection = selection with { BossModAI = 1 }; break;
            case "profile-off": profile.Enabled = false; break;
            case "profile-changed": selection = selection with { Profile = profile.Clone() }; break;
            case "provider-changed": selection = selection with { Provider = "BMR" }; break;
            case "provider-reloaded": native.Reload(); break;
            case "preset-missing": native.PresetDefinitions["Next"] = "{\"Name\":\"Renamed\"}"; break;
            case "write-rejected": native.RejectRuntimeWrite = true; break;
        }
        native.Writes.Clear();
        Assert.False(service.ObserveOwnedDeathRecovery(selection, false, true, change != "held", true));
        var writes = native.Writes.ToArray();
        profile.Enabled = true;
        Assert.False(service.ObserveOwnedDeathRecovery(selection, false, true, true, true));
        Assert.Equal(writes, native.Writes);
        if (change != "write-rejected") Assert.Empty(native.Writes);
        if (change == "external-preset") Assert.Equal(new[] { "External" }, native.Active);
        if (change == "ai-off") Assert.False(native.AiEnabled);
        Assert.Equal(change != "native-death-policy-off", native.ClearPresetOnDeath);
    }

    [Fact]
    public void CombatUpdateObservesLifeDeathAndRevivalAfterCompletedDutyBootstrap()
    {
        var native = new NativeBossModProvider("BMR", "Original", internalName: "GodMod") { AiEnabled = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, native.Log, 5,
            commandSender: native.SendCommand);
        runtime.StopActivity();
        runtime.Profile.BossModAI = 0;
        runtime.PlayerHp = 100;
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.Conditions.Add(ConditionFlag.InCombat);
        runtime.Combat.Update();
        // Model the native AI manager's confirmed living preset after AI startup.
        native.Active = ["Next"];
        native.ForceDisabled = false;
        runtime.Combat.Update();

        runtime.PlayerHp = 0;
        runtime.Conditions.Add(ConditionFlag.Unconscious);
        runtime.Conditions.Remove(ConditionFlag.InCombat);
        native.Active.Clear();
        native.ForceDisabled = true;
        runtime.Combat.Update();
        Assert.Equal("Waiting for revival", runtime.Combat.StateDetail);

        runtime.PlayerHp = 100;
        runtime.Conditions.Remove(ConditionFlag.Unconscious);
        native.Writes.Clear();
        runtime.Combat.Update();
        Assert.Equal(new[] { "Next" }, native.Active);
        Assert.Equal(new[] { "BossMod.Presets.SetActive Next" }, native.Writes);
        runtime.Combat.Update();
        Assert.Equal(new[] { "BossMod.Presets.SetActive Next" }, native.Writes);
        Assert.True(native.ClearPresetOnDeath);
    }

    [Fact]
    public void JobStoneWritesRequireTheAdmittedProviderAndFreshDutyState()
    {
        var godMod = new NativeBossModProvider("GodMod", "Original", internalName: "GodMod");
        using var service = godMod.CreateService();
        using var runtime = new QuestingCombatRuntime(service, godMod.Interface, godMod.Log, 0);
        runtime.Profile.ActivationMode = FrenRiderActivationMode.DutyOnly;
        runtime.Profile.EquipJobStoneForCurrentClass = true;

        var jobStones = new JobStoneEquipService(runtime.Host);
        var canWrite = typeof(JobStoneEquipService).GetMethod("CanWrite", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bool CanWrite(string provider) => (bool)canWrite.Invoke(jobStones, [runtime.Profile, runtime.ContentId, provider])!;

        Assert.False(runtime.Host.IsFrenRiderEffectivelyEnabled);
        Assert.True(CanWrite("GodMod"));
        godMod.BeforePresetRead = () => runtime.Conditions.Add(ConditionFlag.BoundByDuty95);
        Assert.False(CanWrite("GodMod"));
        godMod.BeforePresetRead = null;
        runtime.Conditions.Clear();
        godMod.UnavailableChannel = "BossMod.Presets.GetForceDisabled";
        Assert.False(CanWrite("GodMod"));
        godMod.UnavailableChannel = null;
        godMod.Loaded = false;
        Assert.False(CanWrite("GodMod"));

        var bmr = new NativeBossModProvider("BMR", "Original");
        var gmc = new NativeBossModProvider("BMR", "", internalName: "BMRVariantLoader");
        godMod.InstalledPluginsOverride = [bmr.Exposed];
        Assert.False(CanWrite("BMR"));
        godMod.InstalledPluginsOverride = [bmr.Exposed, gmc.Exposed];
        Assert.False(CanWrite("BMR"));
        godMod.GmcReady = true;
        Assert.True(CanWrite("BMR"));
        Assert.False(CanWrite("GodMod"));
        godMod.InstalledPluginsOverride = [godMod.Exposed, bmr.Exposed, gmc.Exposed];
        Assert.False(CanWrite("GodMod"));
        Assert.False(CanWrite("BMR"));
        Assert.Empty(godMod.Writes);
    }

    private sealed class NativeBossModProvider
    {
        internal bool Loaded = true;
        internal bool GmcReady;
        internal Action? BeforePresetRead;
        internal IExposedPlugin[]? InstalledPluginsOverride;
        internal IExposedPlugin Exposed => (IExposedPlugin)wrapper;
        internal bool AcceptDaedalusCommands;
        internal bool RejectPresetWrite, ModernPresetCreateUnavailable;
        internal string? LegacyPresetCreateResult;
        internal int PresetCreates;
        internal readonly Dictionary<string, string> PresetDefinitions = [];
        internal Action<string>? PresetWriteCallback;
        internal bool EmulateVbmMultibox;
        internal readonly IDalamudPluginInterface Interface;
        internal readonly IPluginLog Log;
        internal readonly List<string> Writes = [];
        internal readonly List<string> Warnings = [];
        internal List<string> Active;
        internal bool ForceDisabled;
        internal bool RejectRuntimeWrite;
        internal bool IgnoreAiStop;
        internal int AiStops;
        internal int ExactSelectorRestores;
        internal int ModifiedNotifications => ((NativeConfigModified)node.GetType().GetField("Modified")!.GetValue(node)!).Notifications;
        internal Action? SelectorWriteCallback;
        internal Action? RuntimeWriteCallback;
        internal string? UnavailableChannel;
        internal double Distance = 7.5;
        private readonly object node;
        private readonly object autorotationConfig;
        private readonly object? aiManager;
        private readonly object wrapper;
        private readonly Type pluginType;
        private readonly object database;
        private readonly object? host;
        internal readonly object ConfigRoot;
        internal bool ClearPresetOnDeath
        {
            get => (bool)autorotationConfig.GetType().GetField("ClearPresetOnDeath")!.GetValue(autorotationConfig)!;
            set => autorotationConfig.GetType().GetField("ClearPresetOnDeath")!.SetValue(autorotationConfig, value);
        }

        private FieldInfo SelectorField => node.GetType().GetField("PresetName") ?? node.GetType().GetField("AIAutorotPresetName")!;

        internal string? Selector
        {
            get => (string?)SelectorField.GetValue(node);
            set => SelectorField.SetValue(node, value);
        }
        internal bool AiEnabled
        {
            get => (bool)node.GetType().GetField("Enabled")!.GetValue(node)!;
            set
            {
                node.GetType().GetField("Enabled")!.SetValue(node, value);
                var behavior = aiManager?.GetType().GetField("Beh");
                if (behavior is not null)
                    behavior.SetValue(aiManager, value ? Activator.CreateInstance(behavior.FieldType) : null);
            }
        }

        internal bool ManualTarget
        {
            get => (bool)node.GetType().GetField("ManualTarget")!.GetValue(node)!;
            set => node.GetType().GetField("ManualTarget")!.SetValue(node, value);
        }

        internal string? CachedPresetName
        {
            get
            {
                var preset = aiManager?.GetType().GetField("AiPreset")!.GetValue(aiManager);
                return preset?.GetType().GetField("Name")!.GetValue(preset) as string;
            }
            set
            {
                var presetField = aiManager?.GetType().GetField("AiPreset");
                if (presetField is null) return;
                var preset = value is null ? null : Activator.CreateInstance(presetField.FieldType);
                if (preset is not null) presetField.FieldType.GetField("Name")!.SetValue(preset, value);
                presetField.SetValue(aiManager, preset);
            }
        }

        internal string? BehaviorPresetName
        {
            get
            {
                var behavior = aiManager?.GetType().GetField("Beh")!.GetValue(aiManager);
                var preset = behavior?.GetType().GetField("AIPreset")!.GetValue(behavior);
                return preset?.GetType().GetField("Name")!.GetValue(preset) as string;
            }
        }

        private void SetAiPreset(string? name)
        {
            Selector = name;
            CachedPresetName = name;
            var behavior = aiManager?.GetType().GetField("Beh")!.GetValue(aiManager);
            if (behavior is not null)
                behavior.GetType().GetField("AIPreset")!.SetValue(behavior, aiManager!.GetType().GetField("AiPreset")!.GetValue(aiManager));
        }

        internal int FollowSlot
        {
            get => (int)node.GetType().GetField("FollowSlot")!.GetValue(node)!;
            set => node.GetType().GetField("FollowSlot")!.SetValue(node, value);
        }

        internal bool FollowTarget
        {
            get => (bool)node.GetType().GetField("FollowTarget")!.GetValue(node)!;
            set => node.GetType().GetField("FollowTarget")!.SetValue(node, value);
        }

        internal NativeBossModProvider(string provider, string names, bool disabled = false, bool exposeStop = true,
            string? internalName = null, bool exposeExactSelectorRestore = true, bool exposeDhogHealers = false, bool usePlanner = false)
        {
            Active = names.Length == 0 ? [] : names.Split('|').ToList();
            ForceDisabled = disabled;
            var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FrenRiderNativeBossMod" + Guid.NewGuid().ToString("N")),
                AssemblyBuilderAccess.Run).DefineDynamicModule("NativeProvider");
            if (usePlanner)
                module.DefineType("BossMod.Autorotation.PlanManager", TypeAttributes.Public).CreateType();
            if (exposeDhogHealers)
            {
                var registry = module.DefineType("BossMod.Autorotation.RotationModuleRegistry", TypeAttributes.Public);
                var modules = registry.DefineField("Modules", typeof(System.Collections.IDictionary), FieldAttributes.Public | FieldAttributes.Static);
                var namesField = registry.DefineField("Names", typeof(Dictionary<string, Type>), FieldAttributes.Public | FieldAttributes.Static);
                var find = registry.DefineMethod("FindType", MethodAttributes.Public | MethodAttributes.Static, typeof(Type), [typeof(string)]);
                var il = find.GetILGenerator();
                il.Emit(OpCodes.Ldsfld, namesField);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, typeof(Dictionary<string, Type>).GetProperty("Item")!.GetMethod!);
                il.Emit(OpCodes.Ret);
                var registryType = registry.CreateType()!;
                var registered = new System.Collections.Hashtable();
                var byName = new Dictionary<string, Type>();
                foreach (var job in new[] { "WHM", "SCH", "AST", "SGE" })
                {
                    var name = "BMRVariantModulePack.Autorotation.Dhog.Dhog" + job;
                    var type = module.DefineType(name, TypeAttributes.Public).CreateType()!;
                    registered[type] = new object();
                    byName[name] = type;
                }
                registryType.GetField(modules.Name)!.SetValue(null, registered);
                registryType.GetField(namesField.Name)!.SetValue(null, byName);
            }
            var configNodeType = module.DefineType("BossMod.ConfigNode", TypeAttributes.Public | TypeAttributes.Abstract).CreateType()!;
            var nodeBuilder = module.DefineType("BossMod.AI.AIConfig", TypeAttributes.Public, configNodeType);
            nodeBuilder.DefineField("Enabled", typeof(bool), FieldAttributes.Public);
            nodeBuilder.DefineField("ManualTarget", typeof(bool), FieldAttributes.Public);
            nodeBuilder.DefineField(usePlanner ? "PresetName" : "AIAutorotPresetName", typeof(string), FieldAttributes.Public);
            nodeBuilder.DefineField("FollowSlot", typeof(int), FieldAttributes.Public);
            nodeBuilder.DefineField("FollowTarget", typeof(bool), FieldAttributes.Public);
            nodeBuilder.DefineField("Modified", typeof(object), FieldAttributes.Public);
            var nodeType = nodeBuilder.CreateType()!;
            node = Activator.CreateInstance(nodeType)!;
            nodeType.GetField("Modified")!.SetValue(node, new NativeConfigModified());
            Selector = "Original";
            var dictionaryType = typeof(Dictionary<,>).MakeGenericType(typeof(Type), configNodeType);
            var configBuilder = module.DefineType("BossMod.ConfigRoot", TypeAttributes.Public);
            var nodesField = configBuilder.DefineField("_nodes", dictionaryType, FieldAttributes.Private);
            MethodBuilder? typedAccessor = null;
            if (provider == "VBM")
            {
                var nodesGetter = configBuilder.DefineMethod("get_Nodes",
                    MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                    typeof(IEnumerable<Type>), Type.EmptyTypes);
                var nodesIl = nodesGetter.GetILGenerator();
                nodesIl.Emit(OpCodes.Ldarg_0);
                nodesIl.Emit(OpCodes.Ldfld, nodesField);
                nodesIl.Emit(OpCodes.Callvirt, dictionaryType.GetProperty("Keys")!.GetMethod!);
                nodesIl.Emit(OpCodes.Ret);
                configBuilder.DefineProperty("Nodes", PropertyAttributes.None, typeof(IEnumerable<Type>), Type.EmptyTypes)
                    .SetGetMethod(nodesGetter);
                typedAccessor = configBuilder.DefineMethod("Get", MethodAttributes.Public);
                var typedArgument = typedAccessor.DefineGenericParameters("T")[0];
                typedArgument.SetBaseTypeConstraint(configNodeType);
                typedAccessor.SetReturnType(typedArgument);
                typedAccessor.SetParameters(typeof(Type));
                var typedIl = typedAccessor.GetILGenerator();
                typedIl.Emit(OpCodes.Ldarg_0);
                typedIl.Emit(OpCodes.Ldfld, nodesField);
                typedIl.Emit(OpCodes.Ldarg_1);
                typedIl.Emit(OpCodes.Callvirt, dictionaryType.GetProperty("Item")!.GetMethod!);
                typedIl.Emit(OpCodes.Unbox_Any, typedArgument);
                typedIl.Emit(OpCodes.Ret);
            }
            var accessor = configBuilder.DefineMethod("Get", MethodAttributes.Public);
            var configArgument = accessor.DefineGenericParameters("T")[0];
            configArgument.SetBaseTypeConstraint(configNodeType);
            accessor.SetReturnType(configArgument);
            var configIl = accessor.GetILGenerator();
            configIl.Emit(OpCodes.Ldarg_0);
            if (typedAccessor is null)
                configIl.Emit(OpCodes.Ldfld, nodesField);
            configIl.Emit(OpCodes.Ldtoken, configArgument);
            configIl.Emit(OpCodes.Call, typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!);
            configIl.Emit(typedAccessor is null ? OpCodes.Callvirt : OpCodes.Call,
                typedAccessor is null ? dictionaryType.GetProperty("Item")!.GetMethod! : typedAccessor.MakeGenericMethod(configArgument));
            if (typedAccessor is null)
                configIl.Emit(OpCodes.Unbox_Any, configArgument);
            configIl.Emit(OpCodes.Ret);
            var configType = configBuilder.CreateType()!;
            ConfigRoot = Activator.CreateInstance(configType)!;
            var nodes = (System.Collections.IDictionary)Activator.CreateInstance(dictionaryType)!;
            nodes.Add(nodeType, node);
            var autorotationBuilder = module.DefineType("BossMod.Autorotation.AutorotationConfig", TypeAttributes.Public, configNodeType);
            autorotationBuilder.DefineField("ClearPresetOnDeath", typeof(bool), FieldAttributes.Public);
            autorotationBuilder.DefineField("ClearForceDisableOnCombatEnd", typeof(bool), FieldAttributes.Public);
            var autorotationType = autorotationBuilder.CreateType()!;
            autorotationConfig = Activator.CreateInstance(autorotationType)!;
            ClearPresetOnDeath = true;
            autorotationType.GetField("ClearForceDisableOnCombatEnd")!.SetValue(autorotationConfig, true);
            nodes.Add(autorotationType, autorotationConfig);
            configType.GetField("_nodes", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(ConfigRoot, nodes);
            var serviceBuilder = module.DefineType("BossMod.Service", TypeAttributes.Public);
            serviceBuilder.DefineField("Config", configType, FieldAttributes.Public | FieldAttributes.Static);
            var serviceType = serviceBuilder.CreateType()!;
            serviceType.GetField("Config")!.SetValue(null, ConfigRoot);
            if (provider == "BMR")
            {
                var presetBuilder = module.DefineType("BossMod.Autorotation.Preset", TypeAttributes.Public);
                presetBuilder.DefineField("Name", typeof(string), FieldAttributes.Public);
                var presetType = presetBuilder.CreateType()!;
                var behaviorBuilder = module.DefineType("BossMod.AI.AIBehaviour", TypeAttributes.Public);
                behaviorBuilder.DefineField("AIPreset", presetType, FieldAttributes.Public);
                var behaviorType = behaviorBuilder.CreateType()!;
                var managerBuilder = module.DefineType("BossMod.AI.AIManager", TypeAttributes.Public);
                managerBuilder.DefineField("Instance", managerBuilder, FieldAttributes.Public | FieldAttributes.Static);
                managerBuilder.DefineField("_config", nodeType, FieldAttributes.Private | FieldAttributes.Static);
                managerBuilder.DefineField("Beh", behaviorType, FieldAttributes.Public);
                managerBuilder.DefineField("AiPreset", presetType, FieldAttributes.Public);
                var presetAction = managerBuilder.DefineField("PresetAction", typeof(Action<object>), FieldAttributes.Public);
                if (exposeExactSelectorRestore)
                {
                    var setPreset = managerBuilder.DefineMethod("SetAIPreset", MethodAttributes.Public, typeof(void), new[] { presetType });
                    var setIl = setPreset.GetILGenerator();
                    setIl.Emit(OpCodes.Ldarg_0);
                    setIl.Emit(OpCodes.Ldfld, presetAction);
                    setIl.Emit(OpCodes.Ldarg_1);
                    setIl.Emit(OpCodes.Callvirt, typeof(Action<object>).GetMethod(nameof(Action<object>.Invoke))!);
                    setIl.Emit(OpCodes.Ret);
                }
                var stopAction = managerBuilder.DefineField("StopAction", typeof(Action), FieldAttributes.Public);
                if (exposeStop)
                {
                    var stopMethod = managerBuilder.DefineMethod("SwitchToIdle", MethodAttributes.Public, typeof(void), Type.EmptyTypes);
                    var stopIl = stopMethod.GetILGenerator();
                    stopIl.Emit(OpCodes.Ldarg_0);
                    stopIl.Emit(OpCodes.Ldfld, stopAction);
                    stopIl.Emit(OpCodes.Callvirt, typeof(Action).GetMethod(nameof(Action.Invoke))!);
                    stopIl.Emit(OpCodes.Ret);
                }
                var managerType = managerBuilder.CreateType()!;
                aiManager = Activator.CreateInstance(managerType)!;
                managerType.GetField("Instance")!.SetValue(null, aiManager);
                managerType.GetField("_config", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, node);
                managerType.GetField("PresetAction")!.SetValue(aiManager, (Action<object?>)(preset =>
                {
                    ExactSelectorRestores++;
                    SetAiPreset(preset?.GetType().GetField("Name")!.GetValue(preset) as string);
                }));
                managerType.GetField("StopAction")!.SetValue(aiManager, (Action)(() =>
                {
                    AiStops++;
                    if (IgnoreAiStop) return;
                    AiEnabled = false;
                    Active = [];
                }));
            }
            var presets = new[] { "Original", "Other", "null", "Next", "External", "Reloaded", "VBM Multibox",
                "FRENRIDER - TANK", "FRENRIDER - MELEE", "FRENRIDER - RANGED", "passive - tank", "passive - melee", "passive - ranged" }
                .Select(name => new NativePreset(name, name == "VBM Multibox")).ToArray();
            database = new NativeRotationDatabase(new NativePresetDatabase(presets, presets, []));
            if (provider == "VBM")
            {
                var tickBuilder = module.DefineType("BossMod.Services.TickService", TypeAttributes.Public);
                tickBuilder.DefineField("_rotationDB", typeof(object), FieldAttributes.Public);
                var tickType = tickBuilder.CreateType()!;
                var tick = Activator.CreateInstance(tickType)!;
                tickType.GetField("_rotationDB")!.SetValue(tick, database);
                host = new NativeHost(new NativeTickServices(tick));
            }
            var pluginBuilder = module.DefineType("BossMod.Plugin", TypeAttributes.Public);
            pluginBuilder.DefineField("_rotationDB", typeof(object), FieldAttributes.Public);
            pluginBuilder.DefineField("Host", typeof(object), FieldAttributes.Public);
            pluginType = pluginBuilder.CreateType()!;
            var wrapperBuilder = module.DefineType("Dalamud.Plugin.Internal.Types.LocalPlugin", TypeAttributes.Public,
                typeof(object), [typeof(IExposedPlugin)]);
            wrapperBuilder.DefineField("instance", typeof(object), FieldAttributes.Public);
            wrapperBuilder.DefineField("Assembly", typeof(Assembly), FieldAttributes.Public);
            foreach (var method in typeof(IExposedPlugin).GetMethods())
            {
                var getter = wrapperBuilder.DefineMethod(method.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
                    method.ReturnType, method.GetParameters().Select(parameter => parameter.ParameterType).ToArray());
                var il = getter.GetILGenerator();
                if (method.Name == "get_InternalName")
                    il.Emit(OpCodes.Ldstr, internalName ?? (provider == "VBM" ? "BossMod" : "BossModReborn"));
                else if (method.Name == "get_IsLoaded")
                    il.Emit(OpCodes.Ldc_I4_1);
                else if (method.ReturnType != typeof(void))
                {
                    if (method.ReturnType.IsValueType)
                    {
                        var local = il.DeclareLocal(method.ReturnType);
                        il.Emit(OpCodes.Ldloca, local);
                        il.Emit(OpCodes.Initobj, method.ReturnType);
                        il.Emit(OpCodes.Ldloc, local);
                    }
                    else il.Emit(OpCodes.Ldnull);
                }
                il.Emit(OpCodes.Ret);
                wrapperBuilder.DefineMethodOverride(getter, method);
            }
            wrapper = Activator.CreateInstance(wrapperBuilder.CreateType()!)!;
            Reload();
            Log = (IPluginLog)Proxy(typeof(IPluginLog), (method, args) =>
            {
                if (method.Name == "Warning" && args?.FirstOrDefault() is string message)
                    Warnings.Add(message);
                return null;
            });
            Interface = (IDalamudPluginInterface)Proxy(typeof(IDalamudPluginInterface), (method, args) => method.Name switch
            {
                "get_InstalledPlugins" => InstalledPluginsOverride ?? (Loaded ? new[] { (IExposedPlugin)wrapper } : Array.Empty<IExposedPlugin>()),
                "get_AssemblyLocation" => new System.IO.FileInfo(typeof(Plugin).Assembly.Location),
                "GetIpcSubscriber" => Proxy(method.ReturnType, (call, values) => Invoke((string)args![0]!, call, values)),
                _ => null,
            });
        }

        internal AutorotIpcService CreateService() => new(Interface, Log);

        internal void Reload()
        {
            var plugin = Activator.CreateInstance(pluginType)!;
            pluginType.GetField("_rotationDB")!.SetValue(plugin, database);
            pluginType.GetField("Host")!.SetValue(plugin, host);
            wrapper.GetType().GetField("instance")!.SetValue(wrapper, plugin);
            wrapper.GetType().GetField("Assembly")!.SetValue(wrapper, pluginType.Assembly);
        }

        internal bool SendCommand(string command)
        {
            Writes.Add(command);
            if (command.StartsWith("/gmai ", StringComparison.Ordinal))
                command = "/bmrai" + command[5..];
            if (command.StartsWith("/bmrai prefdistance ", StringComparison.Ordinal))
                Distance = double.Parse(command["/bmrai prefdistance ".Length..], CultureInfo.InvariantCulture);
            else if (command == "/bmrai manualtarget off")
                ManualTarget = false;
            else if (command.StartsWith("/bmrai follow Slot", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(command["/bmrai follow Slot".Length..], out var slot) && slot is >= 1 and <= 8)
                {
                    FollowSlot = slot - 1;
                    AiEnabled = true;
                    Active.Clear();
                    ForceDisabled = false;
                }
            }
            else if (command is "/bmrai on" or "/bmrai off")
            {
                AiEnabled = command.EndsWith(" on", StringComparison.Ordinal);
                Active.Clear();
                ForceDisabled = false;
            }
            else if (command is "/vbmai on" or "/vbmai off" || command.StartsWith("/vbmai follow ", StringComparison.Ordinal))
            {
                AiEnabled = !command.EndsWith(" off", StringComparison.Ordinal);
                if (EmulateVbmMultibox && !ForceDisabled)
                {
                    Active.RemoveAll(name => name == "VBM Multibox");
                    if (AiEnabled) Active.Add("VBM Multibox");
                }
            }
            return true;
        }

        private object? Invoke(string channel, MethodInfo call, object?[]? values)
        {
            if (UnavailableChannel == channel) throw new InvalidOperationException("native endpoint unavailable");
            if (channel == AutorotIpcService.DaedalusSetEnabledChannel && AcceptDaedalusCommands)
            {
                Writes.Add(channel + " " + values![0]);
                return null;
            }
            if (channel == AutorotIpcService.GmcSuiteReadyChannel) return GmcReady;
            if (channel == AutorotIpcService.GmcSuiteEnsureChannel)
            {
                Writes.Add(channel + " " + values![0]);
                return GmcReady;
            }
            if (channel == "BossMod.Presets.GetForceDisabled")
            {
                BeforePresetRead?.Invoke();
                return ForceDisabled;
            }
            if (channel == "BossMod.AI.GetPreset") return CachedPresetName ?? string.Empty;
            if (channel == "BossMod.Presets.GetActive") return Active.Count == 1 ? Active[0] : null;
            if (channel == "BossMod.Presets.GetActiveList") return Active.ToList();
            if (channel == "BossMod.Presets.Get") return PresetDefinitions.GetValueOrDefault((string)values![0]!)
                ?? JsonSerializer.Serialize(new { Name = (string)values![0]! });
            if (channel == "BossMod.Presets.Create")
            {
                if (values!.Length == 2 && ModernPresetCreateUnavailable || values.Length == 1 && LegacyPresetCreateResult is null)
                    throw new InvalidOperationException("native creation contract unavailable");
                PresetCreates++;
                var json = (string)values[0]!;
                using var document = JsonDocument.Parse(json);
                var createdName = document.RootElement.GetProperty("Name").GetString()!;
                Writes.Add(channel + " " + createdName);
                if (values.Length == 2) Assert.Equal(true, values[1]);
                if (!RejectPresetWrite && (values.Length == 2 || LegacyPresetCreateResult == ""))
                {
                    PresetDefinitions[createdName] = json;
                    PresetWriteCallback?.Invoke(createdName);
                }
                return values.Length == 2 ? !RejectPresetWrite : LegacyPresetCreateResult;
            }
            if (channel == "BossMod.Configuration")
            {
                var arguments = (List<string>)values![0]!;
                if (arguments[1] == "ManualTarget")
                {
                    if ((bool)values[1]!)
                    {
                        Writes.Add("Configuration ManualTarget " + arguments[2]);
                        ManualTarget = bool.Parse(arguments[2]);
                    }
                    return new List<string> { ManualTarget.ToString() };
                }
                if ((bool)values[1]!)
                {
                    Writes.Add("Configuration " + arguments[2]);
                    Distance = double.Parse(arguments[2], CultureInfo.CurrentCulture);
                }
                return new List<string> { Distance.ToString("R", CultureInfo.CurrentCulture) };
            }
            Writes.Add(channel + (values?.FirstOrDefault() is string name ? " " + name : string.Empty));
            if (channel == "BossMod.AI.SetPreset")
            {
                Assert.Equal("InvokeAction", call.Name);
                SetAiPreset(((NativeRotationDatabase)database).Presets.AllPresets.FirstOrDefault(preset =>
                    string.Equals(preset.Name.Trim(), ((string)values![0]!).Trim(), StringComparison.OrdinalIgnoreCase))?.Name);
                SelectorWriteCallback?.Invoke();
                return null;
            }
            if (RejectRuntimeWrite) return false;
            if (channel == "BossMod.Presets.SetActive") { Active = [(string)values![0]!]; ForceDisabled = false; }
            else if (channel == "BossMod.Presets.SetActiveList") { Active = ((List<string>)values![0]!).ToList(); ForceDisabled = false; }
            else if (channel == "BossMod.Presets.ClearActive") { Active.Clear(); ForceDisabled = false; }
            else if (channel == "BossMod.Presets.SetForceDisabled") { Active.Clear(); ForceDisabled = true; }
            else throw new InvalidOperationException("unexpected native endpoint " + channel);
            RuntimeWriteCallback?.Invoke();
            return true;
        }

        private static object Proxy(Type type, Func<MethodInfo, object?[]?, object?> handler)
        {
            var proxy = DispatchProxy.Create(type, typeof(QuestionableTestProxy));
            ((QuestionableTestProxy)proxy).Handler = handler;
            return proxy;
        }
    }

    [Fact]
    public void DungeonRsrUsesActualConfiguredAndEffectiveReadbackWithoutOperatingModeCalls()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        Assert.True(service.TryCaptureDungeonRsrAggro(out var ownership));
        Assert.Empty(native.Writes);
        Assert.Equal(2, native.Configured);
        Assert.True(service.ApplyDungeonRsrAggro(ownership!));
        Assert.Equal("DAD dungeon All Attackable Targets confirmed without changing operating mode.", service.LastStatus);
        Assert.Equal(0, native.Configured);
        Assert.Equal(new[] { "HostileType AllTargetsCanAttack" }, native.Writes);
        Assert.True(service.ApplyDungeonRsrAggro(ownership!));
        Assert.Single(native.Writes);
        Assert.True(service.ReleaseDungeonRsrAggro(ownership!));
        Assert.Equal(2, native.Configured);
        Assert.Equal("HostileType AllTargetsWhenSoloInDuty", native.Writes.Last());
    }

    [Fact]
    public void DungeonRsrPreservesActiveExternalTargetingAndNewerConfiguredValues()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        native.ExternalHostile = 1;
        Assert.False(service.TryCaptureDungeonRsrAggro(out _));
        Assert.Empty(native.Writes);
        native.ExternalHostile = 0;
        Assert.True(service.TryCaptureDungeonRsrAggro(out var ownership));
        Assert.True(service.ApplyDungeonRsrAggro(ownership!));
        Assert.Equal((byte)0, native.ExternalHostile);
        native.ExternalHostile = 4;
        Assert.False(service.ApplyDungeonRsrAggro(ownership!));
        Assert.True(service.ReleaseDungeonRsrAggro(ownership!));
        Assert.Equal(2, native.Configured);
        Assert.Equal((byte)4, native.ExternalHostile);
        native.ExternalHostile = null;
        Assert.True(service.TryCaptureDungeonRsrAggro(out ownership));
        Assert.True(service.ApplyDungeonRsrAggro(ownership!));
        native.Configured = 3;
        native.Writes.Clear();
        Assert.False(service.ApplyDungeonRsrAggro(ownership!));
        Assert.True(service.ReleaseDungeonRsrAggro(ownership!));
        Assert.Equal(3, native.Configured);
        Assert.Empty(native.Writes);
    }

    [Fact]
    public void DungeonRsrRejectsUnconfirmedWritesAndDoesNotRestoreIntoAnotherJobOrProvider()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        Assert.True(service.TryCaptureDungeonRsrAggro(out var ownership));
        native.RejectWrite = true;
        Assert.False(service.ApplyDungeonRsrAggro(ownership!));
        Assert.Equal(2, native.Configured);
        native.RejectWrite = false;
        Assert.True(service.ApplyDungeonRsrAggro(ownership!));
        native.Job = 32;
        native.Writes.Clear();
        Assert.False(service.ApplyDungeonRsrAggro(ownership!));
        Assert.False(service.ReleaseDungeonRsrAggro(ownership!));
        Assert.Equal(4, native.Configured);
        Assert.Empty(native.Writes);
        native.Job = 30;
        native.Reload();
        Assert.False(service.ReleaseDungeonRsrAggro(ownership!));
        Assert.Equal(0, native.Configured);
        Assert.Empty(native.Writes);
    }

    [Fact]
    public void DungeonRsrReleaseRetainsANewerSavedSelectionAndUnavailableReadbackIsExplicit()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        Assert.True(service.TryCaptureDungeonRsrAggro(out var ownership));
        Assert.True(service.ApplyDungeonRsrAggro(ownership!));
        native.Writes.Clear();
        Assert.True(service.ReleaseDungeonRsrAggro(ownership!, preserveNewerSelection: true));
        Assert.Equal(0, native.Configured);
        Assert.Empty(native.Writes);
        native.Job = 0;
        Assert.False(service.TryCaptureDungeonRsrAggro(out _));
        Assert.Contains("unavailable", service.LastStatus);
        native.Job = 30;
        native.Unavailable = true;
        Assert.False(service.ReleaseDungeonRsrAggro(ownership!));
        Assert.Contains("unavailable", service.LastStatus);
        Assert.Empty(native.Writes);
    }

    [Fact]
    public void QuestingRsrTransitionsUseTargetOnlyWritesAndResumeTheCurrentSavedTarget()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        var profile = new CharacterConfig { RotationType = 1, RsrAggroType = 3 };
        Assert.True(service.TryCaptureRsrAggro(AutorotIpcService.RsrTargetHostileType.TargetsHaveTarget, out var ownership));
        Assert.True(service.ApplyOwnedRsrAggro(ownership!, CombatService.ResolveRsrTargetHostileType(
            CombatService.ResolveQuestingRsrAggro(profile, true, false))));
        Assert.Equal(1, native.Configured);
        Assert.True(service.ApplyOwnedRsrAggro(ownership!, CombatService.ResolveRsrTargetHostileType(
            CombatService.ResolveQuestingRsrAggro(profile, true, true))));
        Assert.Equal(0, native.Configured);
        profile.RsrAggroType = 4; // A saved preference changed during the run is the stop target.
        Assert.True(service.StopOwnedRsrAggro(ownership!, CombatService.ResolveRsrTargetHostileType(
            CombatService.ResolveQuestingRsrAggro(profile, false, true)), out var confirmed));
        Assert.True(confirmed);
        Assert.Equal(4, native.Configured);
        Assert.Equal(1, profile.RotationType);
        Assert.Equal(4, profile.RsrAggroType);
        Assert.All(native.Writes, command => Assert.StartsWith("HostileType ", command));
        Assert.Equal(4, native.Configured); // Stop releases quest ownership; later cleanup has no pre-quest target to restore.
    }

    [Fact]
    public void QuestingRsrOwnershipRetainsExternalChangesFailuresAndUnreadableSessionIdentity()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        native.ExternalHostile = 4;
        Assert.False(service.TryCaptureRsrAggro(AutorotIpcService.RsrTargetHostileType.TargetsHaveTarget, out _));
        Assert.Empty(native.Writes);
        native.ExternalHostile = null;
        Assert.True(service.TryCaptureRsrAggro(AutorotIpcService.RsrTargetHostileType.TargetsHaveTarget, out var owned));
        native.RejectWrite = true;
        Assert.False(service.ApplyOwnedRsrAggro(owned!, AutorotIpcService.RsrTargetHostileType.TargetsHaveTarget));
        Assert.Null(owned!.ExpectedConfiguredHostile);
        native.RejectWrite = false;
        Assert.True(service.ApplyOwnedRsrAggro(owned, AutorotIpcService.RsrTargetHostileType.TargetsHaveTarget));
        native.Unavailable = true;
        Assert.False(service.TryObserveRsrAggroOwner(owned, out _));
        native.Unavailable = false;
        Assert.True(service.TryObserveRsrAggroOwner(owned, out var matches));
        Assert.True(matches);
        native.Configured = 3;
        native.Writes.Clear();
        Assert.False(service.ApplyOwnedRsrAggro(owned, AutorotIpcService.RsrTargetHostileType.AllTargetsCanAttack));
        Assert.True(service.StopOwnedRsrAggro(owned, AutorotIpcService.RsrTargetHostileType.AllTargetsCanAttack, out var confirmed));
        Assert.False(confirmed);
        Assert.True(service.ReleaseOwnedRsrAggro(owned));
        Assert.Equal(3, native.Configured);
        Assert.Empty(native.Writes);
        native.Job = 32;
        Assert.True(service.TryObserveRsrAggroOwner(owned, out matches));
        Assert.False(matches);
        Assert.False(service.ReleaseOwnedRsrAggro(owned));
        Assert.Empty(native.Writes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void QuestingCombatSoloUpdateChangesOnlyTargetsAcrossEveryOperatingMode(int mode)
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2);
        runtime.Profile.RotationType = mode;
        var saved = JsonSerializer.Serialize(runtime.Profile);
        Assert.True(runtime.RefreshTargets(inDuty: false));
        Assert.Equal(1, native.Configured);
        runtime.Conditions.Add(ConditionFlag.BoundByDuty95);
        var policy = (DutyCombatAuthorityPolicy)runtime.CombatField("dutyCombatAuthorityPolicy")!;
        policy.Update(new(true, true, true, AdsDutyCategory.Solo, false, true, false));
        runtime.Combat.Update();
        runtime.Combat.Update();
        Assert.Equal(DutyCombatAuthority.QuestionableSolo, runtime.Combat.DutyAuthority);
        Assert.Equal(0, native.Configured);
        Assert.Equal(new[] { "HostileType TargetsHaveTarget", "HostileType AllTargetsCanAttack" }, native.Writes);
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Fact]
    public void QuestingCombatReadableStopReleasesOwnershipBeforeLaterDeparture()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2);
        Assert.True(runtime.RefreshTargets(false));
        runtime.Profile.RsrAggroType = 4;
        runtime.StopActivity();
        Assert.True(runtime.RefreshTargets(false));
        Assert.Null(runtime.CombatField("questingRsrAggro"));
        Assert.NotNull(runtime.CombatField("questingRsrStopSelection"));
        Assert.Equal(4, native.Configured);
        native.Writes.Clear();
        runtime.Profile.RotationPlugin = 0;
        Assert.False(runtime.RefreshTargets(false));
        Assert.Null(runtime.CombatField("questingRsrStopSelection"));
        runtime.Combat.ClearExternalAutomationRuntimeState("test departure");
        Assert.Equal(4, native.Configured);
        Assert.Empty(native.Writes);
    }

    [Fact]
    public void QuestingCombatFailedStopRetainsOwnershipAndNeverMarksTheTargetApplied()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2);
        Assert.True(runtime.RefreshTargets(false));
        runtime.Profile.RsrAggroType = 4;
        runtime.StopActivity();
        native.RejectWrite = true;
        Assert.False(runtime.RefreshTargets(false));
        Assert.NotNull(runtime.CombatField("questingRsrAggro"));
        Assert.Null(runtime.CombatField("questingRsrStopSelection"));
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.Equal(1, native.Configured);
        native.RejectWrite = false;
        Assert.True(runtime.RefreshTargets(false));
        Assert.Null(runtime.CombatField("questingRsrAggro"));
        Assert.Equal(4, native.Configured);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuestingCombatStopPreservesNewerNativeOrExternalTargets(bool externalOverride)
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2);
        Assert.True(runtime.RefreshTargets(false));
        if (externalOverride) native.ExternalHostile = 4;
        else native.Configured = 4;
        runtime.StopActivity();
        native.Writes.Clear();
        Assert.False(runtime.RefreshTargets(false));
        Assert.Null(runtime.CombatField("questingRsrAggro"));
        Assert.False(runtime.RefreshTargets(false));
        Assert.False((bool)runtime.Call("ApplyRsrAggro", runtime.Profile)!);
        runtime.Combat.ClearExternalAutomationRuntimeState("test departure");
        Assert.Equal(externalOverride ? (byte)1 : (byte)4, native.Configured);
        Assert.Empty(native.Writes);
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("character")]
    [InlineData("provider")]
    [InlineData("job")]
    [InlineData("reload")]
    [InlineData("logout")]
    public void QuestingCombatDeparturesNeverRestoreIntoAReplacement(string departure)
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2);
        Assert.True(runtime.RefreshTargets(false));
        native.Writes.Clear();
        switch (departure)
        {
            case "profile": runtime.Profile = new CharacterConfig { Enabled = true, RotationPlugin = 2 }; break;
            case "character": runtime.ContentId = 2; break;
            case "provider": runtime.Profile.RotationPlugin = 0; break;
            case "job": native.Job = 32; break;
            case "reload": native.Reload(); break;
            case "logout": runtime.LoggedIn = false; break;
        }
        runtime.StopActivity();
        runtime.RefreshTargets(false);
        Assert.Null(runtime.CombatField("questingRsrAggro"));
        if (departure is "profile" or "provider")
        {
            Assert.Equal(2, native.Configured);
            Assert.Equal(new[] { "HostileType AllTargetsWhenSoloInDuty" }, native.Writes);
        }
        else
        {
            Assert.Equal(departure == "job" ? (byte)4 : (byte)1, native.Configured);
            Assert.Empty(native.Writes);
        }
    }

    [Fact]
    public void QuestingCombatDefersToDadOwnershipAndRetainsAnUnreadableOwner()
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2);
        Assert.True(runtime.RefreshTargets(false));
        var owned = runtime.CombatField("questingRsrAggro");
        native.Unavailable = true;
        Assert.False(runtime.RefreshTargets(false));
        Assert.Same(owned, runtime.CombatField("questingRsrAggro"));
        native.Unavailable = false;
        Assert.True(runtime.Combat.ReleaseQuestingRsrAggroForDeparture("DAD acquisition"));
        Assert.True(service.TryCaptureDungeonRsrAggro(out var dad));
        runtime.SetCombatField("dungeonRsrAggro", new DadDungeonRsrAggroOwnership("run", runtime.Config.QuestionableCharacterIdentity,
            runtime.Profile, 1, 1, runtime.Profile.RsrAggroType, dad!));
        native.Writes.Clear();
        Assert.False(runtime.RefreshTargets(false));
        Assert.Null(runtime.CombatField("questingRsrAggro"));
        Assert.Equal(0, ((CombatSettingsSnapshot)runtime.Call("CaptureCombatSettings", runtime.Profile)!).RsrAggroType);
        Assert.Empty(native.Writes);
    }

    [Fact]
    public void CleanDutyRsrBootstrapWaitsForOperatingModeAcceptance()
    {
        var native = new NativeRsrProvider { Configured = 0, ModeUnavailable = true };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2,
            captureCommands: true);
        runtime.StopActivity();
        runtime.Profile.ActivationMode = FrenRiderActivationMode.AlwaysOn;
        runtime.Profile.RotationType = 0;
        runtime.Profile.RsrAggroType = 0;
        runtime.Profile.AutoRotationType = "none";
        var saved = JsonSerializer.Serialize(runtime.Profile);
        Assert.False(runtime.Activity.QuestAutomationActive);
        Assert.Null(runtime.CombatField("questingRsrAggro"));
        Assert.Null(runtime.CombatField("dungeonRsrAggro"));
        Assert.Null(runtime.CombatField("questingRsrStopSelection"));

        // Targeting remains available. The captured chat transport accepts
        // commands without changing native mode, just as an enqueue can do.
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.Combat.Update();
        var authority = (DutyCombatAuthorityPolicy)runtime.CombatField("dutyCombatAuthorityPolicy")!;
        Assert.Contains("HostileType AllTargetsCanAttack", native.Writes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Off, native.Mode);
        Assert.Empty(native.Modes);
        Assert.False(authority.FrenRiderBootstrapComplete);
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));

        native.ModeUnavailable = false;
        runtime.SetCombatField("lastRotationToggleMs", 0L);
        runtime.Combat.Update();
        Assert.True(authority.FrenRiderBootstrapComplete);
        Assert.Equal(new[] { AutorotIpcService.RsrStateCommandType.Auto }, native.Modes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Auto, native.Mode);
        Assert.Equal((byte)0, native.Configured);

        native.Mode = AutorotIpcService.RsrStateCommandType.Off;
        runtime.SetCombatField("lastRotationToggleMs", 0L);
        runtime.Combat.Update();
        runtime.Combat.Update();
        Assert.Single(native.Modes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Off, native.Mode);
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Fact]
    public void CastingRecoveryUsesCurrentSingleAssemblySettings()
    {
        var native = new NativeRsrProvider();
        var recovery = (BossModActionTweaksService)RuntimeHelpers.GetUninitializedObject(typeof(BossModActionTweaksService));
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(BossModActionTweaksService).GetField("pluginInterface", fields)!.SetValue(recovery, native.Interface);
        typeof(BossModActionTweaksService).GetField("log", fields)!.SetValue(recovery, QuestingCombatRuntime.SilentLog());
        var setting = (CastingMovementSetting?)typeof(BossModActionTweaksService).GetMethod("ReadRecoverySetting", fields)!
            .Invoke(recovery, ["RotationSolver", "RSR", true]);

        Assert.NotNull(setting);
        Assert.True(setting.Read());
        setting.Write(false);
        Assert.False(native.PoslockCasting);
        Assert.False(setting.Read());
        setting.Write(true);
        Assert.True(native.PoslockCasting);
        Assert.True(setting.Read());
        Assert.Empty(native.Writes); // Temporary property edits do not dispatch saved-setting IPC.
    }

    [Fact]
    public void DutyRsrBootstrapUsesCurrentSingleAssemblyTargetingOnCleanStart()
    {
        var native = new NativeRsrProvider { Configured = 0 };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2,
            captureCommands: true);
        runtime.Profile.ActivationMode = FrenRiderActivationMode.AlwaysOn;
        runtime.Profile.RotationType = 0;
        runtime.Profile.RsrAggroType = 0;
        runtime.Profile.AutoRotationType = "none";
        var saved = JsonSerializer.Serialize(runtime.Profile);
        Assert.True(runtime.Activity.QuestAutomationActive);
        Assert.Null(runtime.CombatField("questingRsrAggro"));
        Assert.Null(runtime.CombatField("dungeonRsrAggro"));
        Assert.Null(runtime.CombatField("questingRsrStopSelection"));
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Off, native.Mode);

        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.Combat.Update();
        Assert.NotNull(runtime.CombatField("questingRsrAggro"));
        Assert.True(((DutyCombatAuthorityPolicy)runtime.CombatField("dutyCombatAuthorityPolicy")!).FrenRiderBootstrapComplete);
        Assert.Equal(new[] { AutorotIpcService.RsrStateCommandType.Auto }, native.Modes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Auto, native.Mode);
        Assert.Equal((byte)0, native.Configured);
        Assert.NotNull(runtime.CombatField("lastAppliedCombatSettings"));

        native.Mode = AutorotIpcService.RsrStateCommandType.Off;
        runtime.SetCombatField("lastRotationToggleMs", 0L);
        runtime.Combat.Update();
        runtime.Combat.Update();
        Assert.Single(native.Modes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Off, native.Mode);
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DutyRsrBootstrapRemainsPendingUntilTargetingProviderReturns(bool midDutyEnable)
    {
        var native = new NativeRsrProvider { Configured = 1 };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2,
            captureCommands: true);
        runtime.Profile.RsrAggroType = 1;
        runtime.Profile.AutoRotationType = "none";
        var saved = JsonSerializer.Serialize(runtime.Profile);

        if (midDutyEnable)
        {
            runtime.Conditions.Add(ConditionFlag.BoundByDuty);
            runtime.Profile.Enabled = false;
            runtime.Combat.Update();
            Assert.Empty(native.Modes);
            runtime.Profile.Enabled = true;
        }
        // The normal questing path already acquired targeting. Its pending
        // release must not consume combat startup while RSR reloads.
        Assert.True(runtime.RefreshTargets(inDuty: midDutyEnable));
        runtime.StopActivity();
        native.Unavailable = true;
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        runtime.Combat.Update();
        var authority = (DutyCombatAuthorityPolicy)runtime.CombatField("dutyCombatAuthorityPolicy")!;
        Assert.Equal(DutyCombatAuthority.FrenRider, runtime.Combat.DutyAuthority);
        Assert.Empty(native.Modes);
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.False(authority.FrenRiderBootstrapComplete);

        native.Unavailable = false;
        runtime.SetCombatField("lastRotationToggleMs", 0L); // Next existing cooldown opportunity; no wall-clock wait.
        runtime.Combat.Update();
        Assert.True(authority.FrenRiderBootstrapComplete);
        Assert.Equal(new[] { AutorotIpcService.RsrStateCommandType.Auto }, native.Modes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Auto, native.Mode);
        Assert.Equal((byte)1, native.Configured);
        Assert.NotNull(runtime.CombatField("lastAppliedCombatSettings"));

        // A later external Off choice is not a request to bootstrap again.
        native.Mode = AutorotIpcService.RsrStateCommandType.Off;
        runtime.Combat.Update();
        runtime.Combat.Update();
        Assert.Single(native.Modes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Off, native.Mode);
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Fact]
    public void DutyRsrBootstrapWaitsForConfirmedTargetingBeforeSubmittingAuto()
    {
        var native = new NativeRsrProvider { Configured = 1 };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2,
            captureCommands: true);
        runtime.Profile.RsrAggroType = 1;
        runtime.Profile.AutoRotationType = "none";
        var saved = JsonSerializer.Serialize(runtime.Profile);
        Assert.True(runtime.RefreshTargets(inDuty: false));
        native.RejectWrite = true;
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);

        runtime.Combat.Update();
        var authority = (DutyCombatAuthorityPolicy)runtime.CombatField("dutyCombatAuthorityPolicy")!;
        Assert.Contains("HostileType AllTargetsCanAttack", native.Writes);
        Assert.Equal((byte)1, native.Configured); // Callable IPC did not confirm its targeting write.
        Assert.Empty(native.Modes);
        Assert.Null(runtime.CombatField("lastAppliedCombatSettings"));
        Assert.False(authority.FrenRiderBootstrapComplete);

        native.RejectWrite = false;
        runtime.SetCombatField("lastRotationToggleMs", 0L);
        runtime.Combat.Update();
        Assert.True(authority.FrenRiderBootstrapComplete);
        Assert.Equal((byte)0, native.Configured); // Existing questing duty policy, not a saved-profile edit.
        Assert.Equal(new[] { AutorotIpcService.RsrStateCommandType.Auto }, native.Modes);
        native.Mode = AutorotIpcService.RsrStateCommandType.Off;
        runtime.Combat.Update();
        runtime.Combat.Update();
        Assert.Single(native.Modes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Off, native.Mode);
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Theory]
    [InlineData(1, AutorotIpcService.RsrStateCommandType.Manual)]
    [InlineData(2, AutorotIpcService.RsrStateCommandType.Off)]
    public void DutyRsrBootstrapPreservesManualAndNone(int rotationType, AutorotIpcService.RsrStateCommandType expected)
    {
        var native = new NativeRsrProvider { Configured = 1 };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2,
            captureCommands: true);
        runtime.StopActivity();
        runtime.Profile.RotationType = rotationType;
        runtime.Profile.RsrAggroType = 1;
        runtime.Profile.AutoRotationType = "none";
        var saved = JsonSerializer.Serialize(runtime.Profile);
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        native.Unavailable = rotationType == 2; // An intentional None requires no provider to acknowledge it.

        runtime.Combat.Update();
        var authority = (DutyCombatAuthorityPolicy)runtime.CombatField("dutyCombatAuthorityPolicy")!;
        Assert.True(authority.FrenRiderBootstrapComplete);
        runtime.Combat.Update();
        Assert.Equal(expected, native.Mode);
        if (rotationType == 2) Assert.Empty(native.Modes);
        else Assert.Equal(new[] { expected }, native.Modes);
        Assert.DoesNotContain(runtime.Commands, command => command.StartsWith("/rotation auto", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));

        if (rotationType != 2) return;
        native.Unavailable = false;
        runtime.Profile.RotationType = 0; // Explicit mid-duty edit uses the normal settings-refresh path.
        runtime.Combat.Update();
        runtime.SetCombatField("pendingCombatSettingsRefreshMs", 1L);
        runtime.Combat.Update();
        Assert.Equal(new[] { AutorotIpcService.RsrStateCommandType.Auto }, native.Modes);
        Assert.Equal(AutorotIpcService.RsrStateCommandType.Auto, native.Mode);
        Assert.Equal((byte)1, native.Configured);
    }

    [Fact]
    public void DutyRsrBootstrapRemainsPendingDuringUtilityWorkAndActivatesOnceAfterRelease()
    {
        var native = new NativeRsrProvider { Configured = 1 };
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 2,
            captureCommands: true);
        runtime.StopActivity();
        runtime.Profile.RsrAggroType = 1;
        runtime.Profile.AutoRotationType = "none";
        var saved = JsonSerializer.Serialize(runtime.Profile);
        runtime.Conditions.Add(ConditionFlag.BoundByDuty);
        var repairState = typeof(AutomationService).GetField("repairFlowState", BindingFlags.Instance | BindingFlags.NonPublic)!;
        repairState.SetValue(runtime.Automation, Enum.Parse(repairState.FieldType, "WaitingForAdsCompletion"));
        runtime.Combat.Update();
        var authority = (DutyCombatAuthorityPolicy)runtime.CombatField("dutyCombatAuthorityPolicy")!;
        Assert.False(authority.FrenRiderBootstrapComplete);
        Assert.Empty(native.Modes);

        repairState.SetValue(runtime.Automation, Enum.Parse(repairState.FieldType, "Idle"));
        runtime.Combat.Update();
        runtime.Combat.Update();
        Assert.True(authority.FrenRiderBootstrapComplete);
        Assert.Equal(new[] { AutorotIpcService.RsrStateCommandType.Auto }, native.Modes);
        Assert.Equal(saved, JsonSerializer.Serialize(runtime.Profile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DutyReturnDeadlineSurvivesPhoenixRecoveryAndHonorsAnActiveRaise(bool raiseAtDeadline)
    {
        var native = new NativeRsrProvider();
        using var service = native.CreateService();
        using var runtime = new QuestingCombatRuntime(service, native.Interface, QuestingCombatRuntime.SilentLog(), 0);
        runtime.Profile.RespawnInsideDuties = true;
        runtime.Profile.RespawnInsideDutiesDelaySeconds = 60;
        runtime.Conditions.UnionWith([ConditionFlag.BoundByDuty, ConditionFlag.Unconscious]);
        var phoenix = runtime.Host.PhoenixDownRecoveryService;
        typeof(PhoenixDownRecoveryService).GetProperty(nameof(PhoenixDownRecoveryService.DeferReturn),
            BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(phoenix, true);
        using var autoYes = new AutoYesService(runtime.Host, Plugin.Condition, Plugin.Log, () => runtime.Profile,
            () => null, () => false);
        typeof(Plugin).GetProperty(nameof(Plugin.AutoYesService))!.SetValue(runtime.Host, autoYes);
        var raise = typeof(AutoYesService).GetProperty(nameof(AutoYesService.RaiseOfferActive))!;
        var respawn = new RespawnService(runtime.Host);
        var canReturn = typeof(RespawnService).GetMethod("CanActAfterRecheck", BindingFlags.Instance | BindingFlags.NonPublic)!;

        respawn.Update(1000);
        respawn.Update(60999);
        Assert.Equal(RespawnState.Waiting, respawn.State);
        Assert.Equal("Unconscious; return in 1s", respawn.StatusText);
        Assert.False((bool)canReturn.Invoke(respawn, [60999L])!);

        raise.SetValue(autoYes, raiseAtDeadline);
        respawn.Update(61000);
        if (raiseAtDeadline)
        {
            Assert.Equal(RespawnState.Waiting, respawn.State);
            Assert.Equal("Raise offer handled by AutoYes", respawn.StatusText);
            Assert.False((bool)canReturn.Invoke(respawn, [61000L])!);
            raise.SetValue(autoYes, false);
            respawn.Update(61001);
        }
        Assert.Equal(RespawnState.Returning, respawn.State);
        Assert.True((bool)canReturn.Invoke(respawn, [61001L])!);
    }

    internal sealed class QuestingCombatRuntime : IDisposable
    {
        private readonly Dictionary<PropertyInfo, object?> savedStatics = new();
        private readonly AccountConfig account;
        private DateTime now = DateTime.UtcNow;
        private bool running = true;
        internal bool LoggedIn = true;
        internal ulong ContentId = 1;
        internal uint? PlayerHp;
        internal uint PlayerJobId;
        internal readonly HashSet<ConditionFlag> Conditions = [];
        internal readonly List<string> Commands = [];
        internal readonly ConfigManager Config;
        internal readonly CombatService Combat;
        internal readonly AutomationService Automation;
        internal readonly QuestionableIpcService Activity;
        private readonly Plugin hostPlugin;
        internal CharacterConfig Profile
        {
            get => account.Characters["character"];
            set => account.Characters["character"] = value;
        }

        internal QuestingCombatRuntime(AutorotIpcService service, IDalamudPluginInterface pluginInterface, IPluginLog log,
            int provider, bool captureCommands = false, Func<string, bool>? commandSender = null)
        {
            try
            {
                ReplaceStatic("Condition", Proxy<ICondition>((method, args) => method.Name == "get_Item" && Conditions.Contains((ConditionFlag)args![0]!)));
                ReplaceStatic("ClientState", Proxy<IClientState>((method, _) => method.Name == "get_IsLoggedIn" ? LoggedIn : Default(method.ReturnType)));
                ReplaceStatic("PlayerState", Proxy<IPlayerState>((method, _) => method.Name == "get_ContentId" ? ContentId : Default(method.ReturnType)));
                var player = Proxy<Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter>((method, _) => method.Name switch
                {
                    "get_CurrentHp" => PlayerHp ?? 0u,
                    "get_ClassJob" => new Lumina.Excel.RowRef<Lumina.Excel.Sheets.ClassJob>(null, PlayerJobId),
                    _ => Default(method.ReturnType),
                });
                ReplaceStatic("ObjectTable", Proxy<IObjectTable>((method, _) =>
                    method.Name == "get_LocalPlayer" && PlayerHp.HasValue ? player : null));
                ReplaceStatic("Log", log);
                ReplaceStatic("PluginInterface", pluginInterface);
                Config = Uninitialized<ConfigManager>();
                account = new AccountConfig { AccountId = "account", Characters = new() { ["character"] = new()
                    { Enabled = true, RotationPlugin = provider, RotationType = 0, RsrAggroType = 3, PositionalInCombat = 3,
                        ConfigureRotationPresetManually = true, AutoRotationType = "Next", BossModAI = 1 } } };
                SetField(Config, "accounts", new Dictionary<string, AccountConfig> { ["account"] = account });
                SetField(Config, "temporaryProfileOverlay", new TemporaryProfileOverlay());
                Config.CurrentAccountId = "account";
                typeof(ConfigManager).GetProperty(nameof(ConfigManager.ActiveCharacterKey))!.SetValue(Config, "character");
                var plugin = Uninitialized<Plugin>();
                hostPlugin = plugin;
                SetProperty(plugin, nameof(Plugin.ConfigManager), Config);
                SetProperty(plugin, nameof(Plugin.AutorotIpcService), service);
                SetProperty(plugin, nameof(Plugin.DaedalusTargetModeService), new DaedalusTargetModeService(pluginInterface,
                    Proxy<ITargetManager>((_, _) => null), Proxy<IToastGui>((_, _) => null), log));
                SetProperty(plugin, nameof(Plugin.ExternalAutomationCleanupService), new ExternalAutomationCleanupService(new FakeCommandSender(), new FakeSnapshotProvider()));
                var ads = new AdsDutyIpcService(() => false, () => false, () => "{}", () => false, () => now);
                SetProperty(plugin, nameof(Plugin.AdsDutyIpcService), ads);
                SetProperty(plugin, nameof(Plugin.AdsIntegrationService), new AdsIntegrationService(ads, () => Profile, () => { }, _ => false, _ => { }, _ => { }));
                SetProperty(plugin, nameof(Plugin.AdsUtilityIpcService), new AdsUtilityIpcService(pluginInterface, log));
                Automation = Uninitialized<AutomationService>();
                SetField(Automation, "plugin", plugin);
                SetProperty(plugin, nameof(Plugin.AutomationService), Automation);
                var coppelia = Uninitialized<CoppeliaPowerlevelLeaseService>();
                SetField(coppelia, "coordinator", Uninitialized<CoppeliaPowerlevelLeaseCoordinator>());
                SetProperty(plugin, nameof(Plugin.CoppeliaPowerlevelLeaseService), coppelia);
                var hyperFocus = Uninitialized<AdsHyperFocusLeaseService>();
                SetField(hyperFocus, "coordinator", Uninitialized<AdsHyperFocusLeaseCoordinator>());
                SetProperty(plugin, nameof(Plugin.AdsHyperFocusLeaseService), hyperFocus);
                SetProperty(plugin, nameof(Plugin.PhoenixDownRecoveryService), Uninitialized<PhoenixDownRecoveryService>());
                var zones = new ZoneService();
                Activity = new QuestionableIpcService(() => running, () => now);
                Activity.Refresh(force: true);
                Combat = new CombatService(plugin, null!, zones, Activity,
                    commandSender ?? (captureCommands ? command => { Commands.Add(command); return true; } : null));
                SetProperty(plugin, nameof(Plugin.CombatService), Combat);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal Plugin Host => hostPlugin;
        internal ChocoboFoodService Food { get; private set; } = null!;
        internal ChocoboSkillService Skills { get; private set; } = null!;
        internal ChocoboExplorationService Exploration { get; private set; } = null!;
        internal int CompanionDispatches { get; private set; }
        private bool activationCollaboratorsInstalled;

        internal void InstallActivationCollaborators(Func<string, bool>? sendCommand = null)
        {
            ReplaceStatic("CommandManager", Proxy<ICommandManager>((method, args) =>
            {
                if (method.Name != "ProcessCommand") return Default(method.ReturnType);
                var command = (string)args![0]!;
                if (sendCommand != null) return sendCommand(command);
                Commands.Add(command);
                return true;
            }));
            ReplaceStatic("PartyList", Proxy<IPartyList>((method, _) => Default(method.ReturnType)));
            var framework = Proxy<IFramework>((method, _) => Default(method.ReturnType));
            var chat = Proxy<IChatGui>((method, _) => Default(method.ReturnType));
            ReplaceStatic("DutyState", Proxy<IDutyState>((method, _) => Default(method.ReturnType)));
            SetProperty(hostPlugin, nameof(Plugin.Configuration), new Configuration());
            SetProperty(hostPlugin, nameof(Plugin.BossModConflictWarningService),
                BossModConflictWarningService.CreateForTesting(() => false, _ => { }, () => 0));
            SetProperty(hostPlugin, nameof(Plugin.RaidModeService),
                new RaidModeService(() => Profile, () => { }, () => new RaidRuntimeFrame(), () => false, () => false));
            SetProperty(hostPlugin, nameof(Plugin.PartyService),
                new PartyService(hostPlugin, Plugin.Log, Proxy<IGameGui>((method, _) => Default(method.ReturnType))));
            SetField(Automation, "jobStoneEquipService", new JobStoneEquipService(hostPlugin));
            Food = new ChocoboFoodService(() => true, () => ContentId, () => Profile,
                _ => new CompanionFoodSnapshot(7, 2, 0), (_, _) => { CompanionDispatches++; return true; }, _ => { }, () => 0);
            Skills = new ChocoboSkillService(() => true, () => ContentId, () => Profile,
                () => new CompanionSnapshot { SkillPoints = 1 }, (_, _) => { CompanionDispatches++; return true; }, _ => { }, () => 0);
            Exploration = new ChocoboExplorationService(() => true, () => ContentId, () => null,
                () => { CompanionDispatches++; return true; }, _ => { }, () => { }, () => { }, _ => { }, () => 0,
                skillsChildReady: () => true, automaticAllowed: () => hostPlugin.IsFrenRiderEffectivelyEnabled);
            SetField(hostPlugin, "chocoboFood", Food);
            SetField(hostPlugin, "chocoboSkills", Skills);
            SetField(hostPlugin, "chocoboExploration", Exploration);
            var zones = new ZoneService();
            SetProperty(hostPlugin, nameof(Plugin.FollowService), new FollowService(hostPlugin, null!, zones));
            SetProperty(hostPlugin, nameof(Plugin.MountService), new MountService(hostPlugin, null!, zones));
            SetProperty(hostPlugin, nameof(Plugin.RespawnService), new RespawnService(hostPlugin));
            SetProperty(hostPlugin, nameof(Plugin.PhoenixDownRecoveryService), new PhoenixDownRecoveryService(
                Proxy<IPhoenixRecoveryRuntime>((method, _) => method.Name == "ReadFrame"
                    ? new PhoenixRecoveryFrame { Config = Profile } : Default(method.ReturnType))));
            var interaction = Uninitialized<DutyInteractService>();
            SetField(interaction, "plugin", hostPlugin);
            SetField(interaction, "interactableKeywords", new List<string>());
            SetProperty(hostPlugin, nameof(Plugin.DutyInteractService), interaction);
            SetProperty(hostPlugin, nameof(Plugin.FrenTeleportService), new FrenTeleportService(hostPlugin, null!, zones));
            SetProperty(hostPlugin, nameof(Plugin.ExitBehaviourService), new ExitBehaviourService(hostPlugin, null!, zones));
            var tweaks = Uninitialized<BossModActionTweaksService>();
            SetField(tweaks, "recovery", new CastingFailureRecovery(() => Array.Empty<CastingMovementSetting>(), _ => { }));
            SetProperty(hostPlugin, nameof(Plugin.BossModActionTweaksService), tweaks);
            SetProperty(hostPlugin, nameof(Plugin.AutoDutyDetectionService),
                new AutoDutyDetectionService(hostPlugin, chat, framework, Plugin.Log,
                    new FrenRider.Windows.AutoDutyWarningWindow(hostPlugin, chat, Plugin.Log)));
            activationCollaboratorsInstalled = true;
        }

        internal void RefreshActivation()
            => typeof(Plugin).GetMethod("RefreshEffectiveActivation", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(hostPlugin, null);

        internal void StopActivity() { running = false; now += TimeSpan.FromSeconds(1); Activity.Refresh(force: true); }
        internal FollowService CreateFollow(Func<string, bool> sendCommand)
        {
            ReplaceStatic("CommandManager", Proxy<ICommandManager>((method, args) =>
                method.Name == "ProcessCommand" ? sendCommand((string)args![0]!) : Default(method.ReturnType)));
            var follow = Uninitialized<FollowService>();
            SetField(follow, "plugin", hostPlugin);
            SetField(follow, "zoneService", new ZoneService());
            return follow;
        }
        internal object? CallFollow(FollowService follow, string method, params object?[] args)
            => typeof(FollowService).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(follow, args);
        internal CoppeliaPowerlevelLeaseCoordinator InstallCoppeliaLease()
        {
            var coordinator = new CoppeliaPowerlevelLeaseCoordinator(() => DateTimeOffset.UtcNow,
                () => new CoppeliaPowerlevelEnvironment(true, "Leader", "Leader", 1, false, "", 0),
                _ => { }, Combat.SuppressForCoppeliaLease);
            SetField(hostPlugin.CoppeliaPowerlevelLeaseService, "coordinator", coordinator);
            return coordinator;
        }
        internal bool RefreshTargets(bool inDuty) => (bool)Call("RefreshQuestingRsrAggro", Profile, inDuty)!;
        internal object? Call(string method, params object?[] args)
            => typeof(CombatService).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Combat, args);
        internal object? CombatField(string name) => typeof(CombatService).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Combat);
        internal void SetCombatField(string name, object value) => SetField(Combat, name, value);
        internal void SetAutoDesynth(string state)
        {
            var type = typeof(AutomationService).GetNestedType("AutoDesynthFlowState", BindingFlags.NonPublic)!;
            SetField(Automation, "autoDesynthFlowState", Enum.Parse(type, state));
            SetField(Automation, "autoDesynthCharacter", 1UL);
            SetField(Automation, "autoDesynthDutyCompletedUtc", DateTime.UtcNow);
            SetProperty(Automation, nameof(AutomationService.AutoDesynthStatus), "Configured desynthesis outcome");
        }
        private static T Uninitialized<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        private static void SetField(object target, string name, object value)
            => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
        private static void SetProperty(object target, string name, object value)
            => target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(target, value);
        private void ReplaceStatic(string name, object value)
        {
            var property = typeof(Plugin).GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic)!;
            savedStatics[property] = property.GetValue(null);
            property.SetValue(null, value);
        }
        internal static IPluginLog SilentLog() => Proxy<IPluginLog>((_, _) => null);
        private static object? Default(Type type) => type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
        private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
        {
            var proxy = DispatchProxy.Create<T, QuestionableTestProxy>();
            ((QuestionableTestProxy)(object)proxy).Handler = handler;
            return proxy;
        }
        public void Dispose()
        {
            if (activationCollaboratorsInstalled)
            {
                hostPlugin.AutoDutyDetectionService.Dispose();
                hostPlugin.ExitBehaviourService.Dispose();
                hostPlugin.PhoenixDownRecoveryService.Dispose();
                Exploration.Dispose();
                hostPlugin.FollowService.Dispose();
                hostPlugin.RaidModeService.Dispose();
            }
            foreach (var (property, value) in savedStatics) property.SetValue(null, value);
        }
    }

    private sealed class NativeRsrProvider
    {
        private static int sequence;
        internal readonly List<string> Writes = [];
        internal readonly List<AutorotIpcService.RsrStateCommandType> Modes = [];
        internal AutorotIpcService.RsrStateCommandType Mode = AutorotIpcService.RsrStateCommandType.Off;
        internal bool RejectWrite;
        internal bool Unavailable;
        internal bool ModeUnavailable;
        private readonly IDalamudPluginInterface pluginInterface;
        internal IDalamudPluginInterface Interface => pluginInterface;
        private readonly Type dataType;
        private readonly Type jobType;
        private readonly Type hostileType;
        private readonly Type overrideType;
        private readonly Type pluginType;
        private readonly object wrapper;
        private readonly object castingSetting;
        private readonly Dictionary<uint, byte> configured = new() { [30] = 2, [32] = 4 };
        internal bool PoslockCasting => (bool)castingSetting.GetType().GetProperty("Value")!.GetValue(castingSetting)!;
        internal uint Job
        {
            get => Convert.ToUInt32(dataType.GetField("CurrentJob")!.GetValue(null));
            set => dataType.GetField("CurrentJob")!.SetValue(null, Enum.ToObject(jobType, value));
        }
        internal byte Configured { get => configured[Job]; set => configured[Job] = value; }
        internal byte? ExternalHostile
        {
            get
            {
                var current = dataType.GetField("External")!.GetValue(null);
                var value = current is null ? null : overrideType.GetField("Hostile")!.GetValue(current);
                return value is null ? null : Convert.ToByte(value);
            }
            set
            {
                var current = value is null ? null : Activator.CreateInstance(overrideType)!;
                if (current is not null) overrideType.GetField("Hostile")!.SetValue(current, Enum.ToObject(hostileType, value!.Value));
                dataType.GetField("External")!.SetValue(null, current);
            }
        }

        internal NativeRsrProvider()
        {
            var version = new Version(90, 0, 0, Interlocked.Increment(ref sequence));
            var commons = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ECommons") { Version = version },
                AssemblyBuilderAccess.Run).DefineDynamicModule("Job");
            var jobs = commons.DefineEnum("ECommons.ExcelServices.Job", TypeAttributes.Public, typeof(uint));
            jobs.DefineLiteral("None", 0U);
            jobs.DefineLiteral("NIN", 30U);
            jobs.DefineLiteral("DRK", 32U);
            jobType = jobs.CreateTypeInfo()!;
            var provider = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("RotationSolver") { Version = version },
                AssemblyBuilderAccess.Run).DefineDynamicModule("Provider");
            var hostile = provider.DefineEnum("RotationSolver.Basic.Data.TargetHostileType", TypeAttributes.Public, typeof(byte));
            foreach (var value in Enum.GetValues<AutorotIpcService.RsrTargetHostileType>())
                hostile.DefineLiteral(value.ToString(), (byte)value);
            hostileType = hostile.CreateTypeInfo()!;
            var overrides = provider.DefineType("RotationSolver.Basic.Data.IpcStateOverrides", TypeAttributes.Public | TypeAttributes.Sealed);
            var optionalHostile = typeof(Nullable<>).MakeGenericType(hostileType);
            var hostileField = overrides.DefineField("Hostile", optionalHostile, FieldAttributes.Public);
            var externalGetter = overrides.DefineMethod("get_HostileType", MethodAttributes.Public | MethodAttributes.SpecialName, optionalHostile, Type.EmptyTypes);
            var il = externalGetter.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, hostileField); il.Emit(OpCodes.Ret);
            var externalProperty = overrides.DefineProperty("HostileType", PropertyAttributes.None, optionalHostile, Type.EmptyTypes);
            externalProperty.SetGetMethod(externalGetter);
            overrideType = overrides.CreateType()!;
            var data = provider.DefineType("RotationSolver.Basic.DataCenter", TypeAttributes.Public);
            var currentJob = data.DefineField("CurrentJob", jobType, FieldAttributes.Public | FieldAttributes.Static);
            var external = data.DefineField("External", overrideType, FieldAttributes.Public | FieldAttributes.Static);
            var jobGetter = data.DefineMethod("get_Job", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName, jobType, Type.EmptyTypes);
            il = jobGetter.GetILGenerator();
            il.Emit(OpCodes.Ldsfld, currentJob); il.Emit(OpCodes.Ret);
            data.DefineProperty("Job", PropertyAttributes.None, jobType, Type.EmptyTypes).SetGetMethod(jobGetter);
            var activeGetter = data.DefineMethod("get_ActiveIpcOverrides", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName, overrideType, Type.EmptyTypes);
            il = activeGetter.GetILGenerator();
            il.Emit(OpCodes.Ldsfld, external); il.Emit(OpCodes.Ret);
            data.DefineProperty("ActiveIpcOverrides", PropertyAttributes.None, overrideType, Type.EmptyTypes).SetGetMethod(activeGetter);
            var casting = provider.DefineType("RotationSolver.Basic.Configuration.SyntheticCastingSetting", TypeAttributes.Public);
            var castingValue = casting.DefineField("storedValue", typeof(bool), FieldAttributes.Private);
            var readCasting = casting.DefineMethod("get_Value", MethodAttributes.Public | MethodAttributes.SpecialName, typeof(bool), Type.EmptyTypes);
            il = readCasting.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, castingValue); il.Emit(OpCodes.Ret);
            var writeCasting = casting.DefineMethod("set_Value", MethodAttributes.Public | MethodAttributes.SpecialName, typeof(void), [typeof(bool)]);
            il = writeCasting.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Stfld, castingValue); il.Emit(OpCodes.Ret);
            var castingProperty = casting.DefineProperty("Value", PropertyAttributes.None, typeof(bool), Type.EmptyTypes);
            castingProperty.SetGetMethod(readCasting); castingProperty.SetSetMethod(writeCasting);
            var castingType = casting.CreateType()!;
            castingSetting = Activator.CreateInstance(castingType)!;
            castingType.GetProperty("Value")!.SetValue(castingSetting, true);
            var configs = provider.DefineType("RotationSolver.Basic.Configuration.Configs", TypeAttributes.Public);
            configs.DefineField("PoslockCasting", castingType, FieldAttributes.Public);
            var values = configs.DefineField("Values", typeof(Dictionary<uint, byte>), FieldAttributes.Public);
            var configuredGetter = configs.DefineMethod("get_HostileType", MethodAttributes.Public | MethodAttributes.SpecialName, hostileType, Type.EmptyTypes);
            il = configuredGetter.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, values); il.Emit(OpCodes.Ldsfld, currentJob);
            il.Emit(OpCodes.Conv_U4); il.Emit(OpCodes.Callvirt, typeof(Dictionary<uint, byte>).GetProperty("Item")!.GetMethod!); il.Emit(OpCodes.Ret);
            configs.DefineProperty("HostileType", PropertyAttributes.None, hostileType, Type.EmptyTypes).SetGetMethod(configuredGetter);
            var configType = configs.CreateType()!;
            var config = Activator.CreateInstance(configType)!;
            configType.GetField("Values")!.SetValue(config, configured);
            configType.GetField("PoslockCasting")!.SetValue(config, castingSetting);
            var service = provider.DefineType("RotationSolver.Basic.Service", TypeAttributes.Public);
            var currentConfig = service.DefineField("CurrentConfig", configType, FieldAttributes.Public | FieldAttributes.Static);
            var configGetter = service.DefineMethod("get_Config", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName, configType, Type.EmptyTypes);
            il = configGetter.GetILGenerator();
            il.Emit(OpCodes.Ldsfld, currentConfig); il.Emit(OpCodes.Ret);
            service.DefineProperty("Config", PropertyAttributes.None, configType, Type.EmptyTypes).SetGetMethod(configGetter);
            var serviceType = service.CreateType()!;
            serviceType.GetField("CurrentConfig")!.SetValue(null, config);
            var effectiveGetter = data.DefineMethod("get_CurrentTargetToHostileType", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName, hostileType, Type.EmptyTypes);
            il = effectiveGetter.GetILGenerator();
            var useConfig = il.DefineLabel();
            var optional = il.DeclareLocal(optionalHostile);
            il.Emit(OpCodes.Ldsfld, external); il.Emit(OpCodes.Brfalse, useConfig);
            il.Emit(OpCodes.Ldsfld, external); il.Emit(OpCodes.Ldfld, overrideType.GetField("Hostile")!); il.Emit(OpCodes.Stloc, optional);
            il.Emit(OpCodes.Ldloca, optional); il.Emit(OpCodes.Call, optionalHostile.GetProperty("HasValue")!.GetMethod!); il.Emit(OpCodes.Brfalse, useConfig);
            il.Emit(OpCodes.Ldloca, optional); il.Emit(OpCodes.Call, optionalHostile.GetProperty("Value")!.GetMethod!); il.Emit(OpCodes.Ret);
            il.MarkLabel(useConfig);
            il.Emit(OpCodes.Call, serviceType.GetProperty("Config")!.GetMethod!);
            il.Emit(OpCodes.Callvirt, configType.GetProperty("HostileType")!.GetMethod!); il.Emit(OpCodes.Ret);
            data.DefineProperty("CurrentTargetToHostileType", PropertyAttributes.None, hostileType, Type.EmptyTypes).SetGetMethod(effectiveGetter);
            dataType = data.CreateType()!;
            Job = 30;
            var plugin = provider.DefineType("RotationSolver.RotationSolverPlugin", TypeAttributes.Public);
            pluginType = plugin.CreateType()!;
            var exposed = provider.DefineType("Dalamud.Plugin.Internal.Types.LocalPlugin", TypeAttributes.Public, typeof(object), [typeof(IExposedPlugin)]);
            exposed.DefineField("instance", typeof(object), FieldAttributes.Public);
            exposed.DefineField("Assembly", typeof(Assembly), FieldAttributes.Public);
            foreach (var method in typeof(IExposedPlugin).GetMethods())
            {
                var getter = exposed.DefineMethod(method.Name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
                    method.ReturnType, method.GetParameters().Select(parameter => parameter.ParameterType).ToArray());
                il = getter.GetILGenerator();
                if (method.Name == "get_InternalName") il.Emit(OpCodes.Ldstr, "RotationSolver");
                else if (method.Name == "get_IsLoaded") il.Emit(OpCodes.Ldc_I4_1);
                else if (method.ReturnType != typeof(void))
                {
                    if (method.ReturnType.IsValueType)
                    {
                        var local = il.DeclareLocal(method.ReturnType);
                        il.Emit(OpCodes.Ldloca, local); il.Emit(OpCodes.Initobj, method.ReturnType); il.Emit(OpCodes.Ldloc, local);
                    }
                    else il.Emit(OpCodes.Ldnull);
                }
                il.Emit(OpCodes.Ret);
                exposed.DefineMethodOverride(getter, method);
            }
            wrapper = Activator.CreateInstance(exposed.CreateType()!)!;
            Reload();
            pluginInterface = (IDalamudPluginInterface)Proxy(typeof(IDalamudPluginInterface), (method, args) =>
            {
                if (Unavailable) throw new InvalidOperationException("native RSR unavailable");
                if (method.Name == "get_InstalledPlugins") return new[] { (IExposedPlugin)wrapper };
                if (method.Name == "GetIpcSubscriber" && (string)args![0]! == "RotationSolverReborn.ChangeOperatingMode")
                {
                    if (ModeUnavailable) throw new InvalidOperationException("native RSR operating-mode endpoint unavailable");
                    return Proxy(method.ReturnType, (call, arguments) =>
                    {
                        Assert.Equal("InvokeAction", call.Name);
                        Mode = (AutorotIpcService.RsrStateCommandType)arguments![0]!;
                        Modes.Add(Mode);
                        return null;
                    });
                }
                if (method.Name != "GetIpcSubscriber" || (string)args![0]! != "RotationSolverReborn.OtherCommand")
                    throw new InvalidOperationException("unexpected RSR channel " + method.Name);
                return Proxy(method.ReturnType, (call, arguments) =>
                {
                    Assert.Equal("InvokeAction", call.Name);
                    Assert.Equal(AutorotIpcService.RsrOtherCommandType.Settings, arguments![0]);
                    var command = (string)arguments[1]!;
                    Writes.Add(command);
                    if (!RejectWrite) Configured = (byte)Enum.Parse<AutorotIpcService.RsrTargetHostileType>(command["HostileType ".Length..]);
                    return null;
                });
            });
        }

        internal AutorotIpcService CreateService() => new(pluginInterface, (IPluginLog)Proxy(typeof(IPluginLog), (_, _) => null));
        internal void Reload()
        {
            wrapper.GetType().GetField("instance")!.SetValue(wrapper, Activator.CreateInstance(pluginType));
            wrapper.GetType().GetField("Assembly")!.SetValue(wrapper, pluginType.Assembly);
        }
        private static object Proxy(Type type, Func<MethodInfo, object?[]?, object?> handler)
        {
            var proxy = DispatchProxy.Create(type, typeof(QuestionableTestProxy));
            ((QuestionableTestProxy)proxy).Handler = handler;
            return proxy;
        }
    }

    [Fact]
    public void CaptureStoresSnapshotsPerAccountAndCharacter()
    {
        var provider = new FakeSnapshotProvider();
        provider.Snapshots[("account", "one")] = Snapshot("account", "one", forbidMovement: true);
        provider.Snapshots[("account", "two")] = Snapshot("account", "two", forbidMovement: false);
        var sender = new FakeCommandSender();
        var service = new ExternalAutomationCleanupService(sender, provider);

        service.CaptureIfMissing("account", "one", "test");
        service.CaptureIfMissing("account", "two", "test");
        service.Cleanup(new CharacterConfig(), "account", "two", "test");

        Assert.Contains("/bmrai forbidmovement off", sender.Commands);
        Assert.DoesNotContain("/bmrai forbidmovement on", sender.Commands);
    }

    [Fact]
    public void RestoreSnapshotReplaysCapturedState()
    {
        var provider = new FakeSnapshotProvider();
        provider.Snapshots[("account", "character")] = Snapshot("account", "character", forbidMovement: true, cbtAutoFollow: true);
        var sender = new FakeCommandSender();
        var service = new ExternalAutomationCleanupService(sender, provider);

        service.CaptureIfMissing("account", "character", "test");
        var result = service.Cleanup(new CharacterConfig(), "account", "character", "test");

        Assert.Equal(ExternalAutomationCleanupState.Restored, result.State);
        Assert.Equal(
            new[]
            {
                "/bmrai forbidmovement on",
                "/bmrai followoutofcombat off",
                "/bmrai followcombat on",
                "/bmrai followmodule off",
                "/vbmai forbidmovement on",
                "/vbmai followoutofcombat off",
                "/vbmai followcombat on",
                "/vbmai followmodule off",
                "/cbt enable AutoFollow",
            },
            sender.Commands);
    }

    [Fact]
    public void RestoreSnapshotTurnsBmrAiOffAfterItsCapturedSettingsWhenIdle()
    {
        var provider = new FakeSnapshotProvider();
        provider.Snapshots[("account", "character")] = Snapshot("account", "character", forbidMovement: true, bmrAiActive: false);
        var sender = new FakeCommandSender();
        var service = new ExternalAutomationCleanupService(sender, provider);

        service.CaptureIfMissing("account", "character", "test");
        var result = service.Cleanup(new CharacterConfig(), "account", "character", "test");

        Assert.Equal(ExternalAutomationCleanupState.Restored, result.State);
        Assert.True(sender.Commands.IndexOf("/bmrai off") > sender.Commands.IndexOf("/bmrai followmodule off"));
        Assert.Contains("/bmrai forbidmovement on", sender.Commands);
        Assert.DoesNotContain("/bmrai on", sender.Commands);
    }

    [Fact]
    public void RestoreSnapshotTurnsBmrAiOnLastWhenCapturedActive()
    {
        var provider = new FakeSnapshotProvider();
        provider.Snapshots[("account", "character")] = Snapshot("account", "character", forbidMovement: true, bmrAiActive: true);
        var sender = new FakeCommandSender();
        var service = new ExternalAutomationCleanupService(sender, provider);

        service.CaptureIfMissing("account", "character", "test");
        var result = service.Cleanup(new CharacterConfig(), "account", "character", "test");

        Assert.Equal(ExternalAutomationCleanupState.Restored, result.State);
        var followModuleIndex = sender.Commands.IndexOf("/bmrai followmodule off");
        var aiOnIndex = sender.Commands.IndexOf("/bmrai on");
        Assert.True(aiOnIndex > followModuleIndex);
        Assert.DoesNotContain("/bmrai off", sender.Commands);
    }

    [Fact]
    public void TurnEverythingOffStopsManagedAutomationAndWrathWhenStarted()
    {
        var provider = new FakeSnapshotProvider();
        var sender = new FakeCommandSender();
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            rsrCleanupController: new AutorotRsrCleanupController(() => true, sender));
        var config = new CharacterConfig { CleanupMode = FrenRiderCleanupMode.TurnEverythingOff };

        service.MarkWrathAutoStarted("account", "character", "test");
        var result = service.Cleanup(config, "account", "character", "test");

        Assert.Equal(ExternalAutomationCleanupState.ForceOff, result.State);
        Assert.Equal(
            new[] { "/bmrai off", "/vbmai off", "/cbt disable AutoFollow", "/wrath auto off" },
            sender.Commands);
        Assert.Contains(AutorotRsrCleanupController.TypedActionLabel, result.Commands);
        Assert.DoesNotContain(AutorotRsrCleanupController.FallbackCommand, sender.Commands);
    }

    [Fact]
    public void TurnEverythingOffDoesNotStopWrathWhenFrenRiderDidNotStartIt()
    {
        var provider = new FakeSnapshotProvider();
        var sender = new FakeCommandSender();
        var service = new ExternalAutomationCleanupService(sender, provider);
        var config = new CharacterConfig { CleanupMode = FrenRiderCleanupMode.TurnEverythingOff };

        service.Cleanup(config, "account", "character", "test");

        Assert.DoesNotContain("/wrath auto off", sender.Commands);
    }

    [Fact]
    public void FailedCommandReportsPartialCleanup()
    {
        var provider = new FakeSnapshotProvider();
        var sender = new FakeCommandSender { FailedCommands = { "/vbmai off" } };
        var service = new ExternalAutomationCleanupService(sender, provider);
        var config = new CharacterConfig { CleanupMode = FrenRiderCleanupMode.TurnEverythingOff };

        var result = service.Cleanup(config, "account", "character", "test");

        Assert.Equal(ExternalAutomationCleanupState.Partial, result.State);
        Assert.Contains("Partial", result.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TypedRsrSuccessDoesNotSendFallbackAndReportsOneCompositeAction()
    {
        var provider = new FakeSnapshotProvider();
        var sender = new FakeCommandSender();
        var controller = new AutorotRsrCleanupController(() => true, sender);
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            rsrCleanupController: controller);

        var result = service.Cleanup(
            new CharacterConfig { CleanupMode = FrenRiderCleanupMode.TurnEverythingOff },
            "account",
            "character",
            "test");

        Assert.Equal(ExternalAutomationCleanupState.ForceOff, result.State);
        Assert.DoesNotContain(AutorotRsrCleanupController.FallbackCommand, sender.Commands);
        Assert.Equal(1, result.Commands.Count(command =>
            command is AutorotRsrCleanupController.TypedActionLabel or AutorotRsrCleanupController.FallbackCommand));
        Assert.Contains(AutorotRsrCleanupController.TypedActionLabel, result.Commands);
    }

    [Fact]
    public void FailedTypedRsrUsesSuccessfulCommandFallbackOnce()
    {
        var provider = new FakeSnapshotProvider();
        var sender = new FakeCommandSender();
        var controller = new AutorotRsrCleanupController(() => false, sender);
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            rsrCleanupController: controller);

        var result = service.Cleanup(
            new CharacterConfig { CleanupMode = FrenRiderCleanupMode.TurnEverythingOff },
            "account",
            "character",
            "test");

        Assert.Equal(ExternalAutomationCleanupState.ForceOff, result.State);
        Assert.Equal(1, sender.Commands.Count(command =>
            command == AutorotRsrCleanupController.FallbackCommand));
        Assert.Contains(AutorotRsrCleanupController.FallbackCommand, result.Commands);
        Assert.DoesNotContain(AutorotRsrCleanupController.TypedActionLabel, result.Commands);
    }

    [Fact]
    public void ThrowingTypedRsrStillUsesCommandFallbackOnce()
    {
        var provider = new FakeSnapshotProvider();
        var sender = new FakeCommandSender();
        var controller = new AutorotRsrCleanupController(
            () => throw new InvalidOperationException("typed IPC unavailable"),
            sender);
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            rsrCleanupController: controller);

        var result = service.Cleanup(
            new CharacterConfig { CleanupMode = FrenRiderCleanupMode.TurnEverythingOff },
            "account",
            "character",
            "test");

        Assert.Equal(ExternalAutomationCleanupState.ForceOff, result.State);
        Assert.Equal(1, sender.Commands.Count(command =>
            command == AutorotRsrCleanupController.FallbackCommand));
        Assert.Contains(AutorotRsrCleanupController.FallbackCommand, result.Commands);
    }

    [Fact]
    public void TypedAndFallbackRsrFailureCountsAsOneFailedCompositeAction()
    {
        var provider = new FakeSnapshotProvider();
        var sender = new FakeCommandSender
        {
            FailedCommands = { AutorotRsrCleanupController.FallbackCommand },
        };
        var controller = new AutorotRsrCleanupController(() => false, sender);
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            rsrCleanupController: controller);

        var result = service.Cleanup(
            new CharacterConfig { CleanupMode = FrenRiderCleanupMode.TurnEverythingOff },
            "account",
            "character",
            "test");

        Assert.Equal(ExternalAutomationCleanupState.Partial, result.State);
        Assert.Contains("1/4", result.StatusText, StringComparison.Ordinal);
        Assert.Equal(1, result.Commands.Count(command =>
            command is AutorotRsrCleanupController.TypedActionLabel or AutorotRsrCleanupController.FallbackCommand));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoreSnapshotRestoresCapturedDaedalusEnabledState(bool capturedEnabled)
    {
        var provider = new FakeSnapshotProvider();
        provider.Snapshots[("account", "character")] = Snapshot("account", "character", forbidMovement: false);
        var sender = new FakeCommandSender();
        var daedalus = new FakeDaedalusAutomationController { ReadEnabled = capturedEnabled };
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            daedalusAutomationController: daedalus);

        service.CaptureIfMissing("account", "character", "test");
        var result = service.Cleanup(new CharacterConfig(), "account", "character", "test");

        Assert.Equal(ExternalAutomationCleanupState.Restored, result.State);
        Assert.Equal(new[] { capturedEnabled }, daedalus.SetRequests);
        Assert.Contains(AutorotDaedalusAutomationController.GetActionLabel(capturedEnabled), result.Commands);
    }

    [Fact]
    public void TurnEverythingOffDisablesDaedalus()
    {
        var provider = new FakeSnapshotProvider();
        var sender = new FakeCommandSender();
        var daedalus = new FakeDaedalusAutomationController();
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            daedalusAutomationController: daedalus);

        var result = service.Cleanup(
            new CharacterConfig { CleanupMode = FrenRiderCleanupMode.TurnEverythingOff },
            "account",
            "character",
            "test");

        Assert.Equal(ExternalAutomationCleanupState.ForceOff, result.State);
        Assert.Equal(new[] { false }, daedalus.SetRequests);
        Assert.Contains(AutorotDaedalusAutomationController.GetActionLabel(false), result.Commands);
    }

    [Fact]
    public void UnavailableDaedalusSnapshotIsReportedWithoutWritingState()
    {
        var provider = new FakeSnapshotProvider();
        provider.Snapshots[("account", "character")] = Snapshot("account", "character", forbidMovement: false);
        var sender = new FakeCommandSender();
        var daedalus = new FakeDaedalusAutomationController { CanRead = false };
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            daedalusAutomationController: daedalus);

        service.CaptureIfMissing("account", "character", "test");
        var result = service.Cleanup(new CharacterConfig(), "account", "character", "test");

        Assert.Equal(ExternalAutomationCleanupState.Partial, result.State);
        Assert.Empty(daedalus.SetRequests);
    }

    [Fact]
    public void FailedDaedalusRestoreReportsPartialCleanup()
    {
        var provider = new FakeSnapshotProvider();
        provider.Snapshots[("account", "character")] = Snapshot("account", "character", forbidMovement: false);
        var sender = new FakeCommandSender();
        var daedalus = new FakeDaedalusAutomationController
        {
            ReadEnabled = true,
            SetSucceeds = false,
        };
        var service = new ExternalAutomationCleanupService(
            sender,
            provider,
            daedalusAutomationController: daedalus);

        service.CaptureIfMissing("account", "character", "test");
        var result = service.Cleanup(new CharacterConfig(), "account", "character", "test");

        Assert.Equal(ExternalAutomationCleanupState.Partial, result.State);
        Assert.Equal(new[] { true }, daedalus.SetRequests);
    }

    private static ExternalAutomationSnapshot Snapshot(
        string accountId,
        string characterKey,
        bool forbidMovement,
        bool cbtAutoFollow = false,
        bool? bmrAiActive = null,
        bool? vbmAiActive = null)
    {
        var bmr = new BossModAutomationSnapshot(
            true,
            bmrAiActive,
            forbidMovement,
            false,
            true,
            false,
            false,
            null,
            string.Empty);
        var vbm = new BossModAutomationSnapshot(
            true,
            vbmAiActive,
            forbidMovement,
            false,
            true,
            false,
            false,
            null,
            string.Empty);
        var cbt = new CbtAutomationSnapshot(true, cbtAutoFollow, string.Empty);
        return new ExternalAutomationSnapshot(accountId, characterKey, bmr, vbm, cbt, DateTimeOffset.UtcNow);
    }

    private sealed class FakeSnapshotProvider : IExternalAutomationSnapshotProvider
    {
        public Dictionary<(string AccountId, string CharacterKey), ExternalAutomationSnapshot> Snapshots { get; } = new();

        public ExternalAutomationSnapshot Capture(string accountId, string characterKey)
            => Snapshots.TryGetValue((accountId, characterKey), out var snapshot)
                ? snapshot
                : Snapshot(accountId, characterKey, forbidMovement: false);
    }

    private sealed class FakeCommandSender : IExternalAutomationCommandSender
    {
        public List<string> Commands { get; } = new();
        public HashSet<string> FailedCommands { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        public bool TrySendCommand(string command)
        {
            Commands.Add(command);
            return !FailedCommands.Contains(command);
        }
    }

    private sealed class FakeDaedalusAutomationController : IDaedalusAutomationController
    {
        public bool CanRead { get; init; } = true;
        public bool ReadEnabled { get; init; }
        public bool SetSucceeds { get; init; } = true;
        public List<bool> SetRequests { get; } = new();

        public bool TryGetEnabled(out bool enabled)
        {
            enabled = ReadEnabled;
            return CanRead;
        }

        public bool TrySetEnabled(bool enabled)
        {
            SetRequests.Add(enabled);
            return SetSucceeds;
        }
    }
}

[CollectionDefinition("Questing combat lifecycle", DisableParallelization = true)]
public sealed class QuestingCombatLifecycleCollection { }
