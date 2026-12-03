using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FrenRider.Services;

namespace FrenRider.Tests;

[Collection("Activation mode static services")]
public sealed class AutomaticHardTargetChooserTests
{
    [Theory]
    [InlineData(true, 1, "BMR", ZoneType.Overworld, false, true)]
    [InlineData(true, 1, "GodMod", ZoneType.Duty, true, true)]
    [InlineData(false, 1, "BMR", ZoneType.Overworld, false, false)]
    [InlineData(true, 0, "BMR", ZoneType.Overworld, false, true)]
    [InlineData(true, 0, "BMR", ZoneType.Duty, true, true)]
    [InlineData(true, 2, "GodMod", ZoneType.Duty, true, false)]
    [InlineData(true, 1, "VBM", ZoneType.Duty, true, false)]
    [InlineData(true, 1, "Unknown", ZoneType.Overworld, false, false)]
    [InlineData(true, 1, "BMR", ZoneType.Duty, false, false)]
    [InlineData(true, 1, "BMR", ZoneType.Overworld, true, false)]
    [InlineData(true, 1, "GodMod", ZoneType.DeepDungeon, true, false)]
    [InlineData(true, 1, "GodMod", ZoneType.Foray, false, false)]
    [InlineData(true, 1, "BMR", ZoneType.Town, false, false)]
    public void AdmissionRequiresOptInSupportedAiModeProviderAndOrdinaryZone(
        bool enabled, int aiMode, string provider, ZoneType zone, bool inDuty, bool allowed)
        => Assert.Equal(allowed, CombatService.CanUseAutomaticTargetFilter(enabled, aiMode, provider, zone, inDuty));

    [Fact]
    public void ActiveAiPresetRequiresFrenRiderToHaveEnabledAiAndSelectedThatPreset()
    {
        var before = new BossModSettingsSnapshot(new(false, []), true, "Preset", null, false);
        var enabled = before with { AiEnabled = true };
        var ownership = new BossModSettingsOwnership("BMR", before);
        ownership.OwnStoredSelector("Preset");
        Assert.False(ownership.OwnsEnabledAiPreset("Preset"));
        ownership.ObserveAiCommand(before, enabled, enabled: true);
        Assert.True(ownership.OwnsEnabledAiPreset("Preset"));
        Assert.False(ownership.OwnsEnabledAiPreset("Other"));
        ownership.ObserveAiCommand(enabled, before, enabled: false);
        Assert.False(ownership.OwnsEnabledAiPreset("Preset"));
    }

    [Fact]
    public void EngagementScopeRestoresTheCapturedSettingAndPreservesAnExternalEdit()
    {
        var gmc = new CompanionAggroConfig { EngageMode = EngageMode.AllAttackable };
        var ownership = new BossModSettingsOwnership("BMR", BossModSettingsSnapshot.Unavailable);
        ownership.ApplyTargetFilterEngagement(gmc, nameof(CompanionAggroConfig.EngageMode));
        Assert.Equal(EngageMode.Engaged, gmc.EngageMode);
        Assert.True(ownership.RestoreTargetFilterEngagement());
        Assert.Equal(EngageMode.AllAttackable, gmc.EngageMode);

        var godMod = new NativeAggroConfig { Engage = EngageMode.AllAttackable };
        ownership = new BossModSettingsOwnership("GodMod", BossModSettingsSnapshot.Unavailable);
        ownership.ApplyTargetFilterEngagement(godMod, nameof(NativeAggroConfig.Engage));
        Assert.Equal(EngageMode.Engaged, godMod.Engage);
        Assert.True(ownership.RestoreTargetFilterEngagement());
        Assert.Equal(EngageMode.AllAttackable, godMod.Engage);

        ownership.ApplyTargetFilterEngagement(godMod, nameof(NativeAggroConfig.Engage));
        godMod.Engage = EngageMode.Auto;
        Assert.True(ownership.RestoreTargetFilterEngagement());
        Assert.Equal(EngageMode.Auto, godMod.Engage);
    }

    private enum EngageMode { Auto, AllAttackable, Engaged }

    private sealed class CompanionAggroConfig
    {
        public EngageMode EngageMode { get; set; }
    }

    private sealed class NativeAggroConfig
    {
        public EngageMode Engage;
    }

    [Theory]
    [InlineData("BossMod.Autorotation.xan.SCH", true)]
    [InlineData("BossMod.Autorotation.xan.HealerAI", true)]
    [InlineData("BossMod.Autorotation.MiscAI.NormalMovement", true)]
    [InlineData("BossMod.Autorotation.MiscAI.AutoTarget", false)]
    [InlineData("BossMod.Autorotation.MiscAI.PassiveAggressive", false)]
    [InlineData("BossMod.Autorotation.xan.TankAI", true)]
    [InlineData("BossMod.Autorotation.akechi.AkechiPLD", true)]
    [InlineData("External.Autorotation.SCH", false)]
    [InlineData(null, false)]
    public void OnlyReviewedCombatModulesAreAdmitted(string? module, bool allowed)
        => Assert.Equal(allowed, AutorotIpcService.IsTargetFilterCompatibleModule(module));

    [Theory]
    [InlineData(null, 1036, 4, true)]
    [InlineData("BossMod.RealmReborn.Dungeon.D01Sastasha.D01Sastasha", 1036, 4, true)]
    [InlineData("BMRVariantModulePack.Modules.RealmReborn.Dungeons.Sastasha.SastashaCastRadar", 1036, 4, true)]
    [InlineData("BossMod.RealmReborn.Dungeon.D01Sastasha.D01Sastasha", 1036, 5, false)]
    [InlineData("BossMod.RealmReborn.Dungeon.D01Sastasha.D01Sastasha", 157, 4, false)]
    [InlineData("BossMod.QuestBattle.SomeQuest", 1036, 4, false)]
    public void SastashaHintOwnersAreAdmittedOnlyInTheMatchingDuty(string? zone, uint territory, uint duty, bool allowed)
        => Assert.Equal(allowed, AutorotIpcService.IsTargetFilterZoneCompatible(zone, territory, duty));

    [Theory]
    [InlineData(30f, 30f, true)]
    [InlineData(30.01f, 30f, false)]
    [InlineData(70f, 10f, false)]
    [InlineData(30f, 15f, false)]
    [InlineData(-1f, 30f, false)]
    [InlineData(float.NaN, 30f, false)]
    [InlineData(1f, float.PositiveInfinity, false)]
    [InlineData(1f, 0f, false)]
    public void RangeRequiresFiniteInputsAndIncludesTheConfiguredBoundary(float distance, float limit, bool allowed)
        => Assert.Equal(allowed, AutomaticHardTargetChooser.AllowsCandidate(0, 0, false, false, distance, limit));

    [Theory]
    [InlineData(42, 42, true, false, true)]
    [InlineData(41, 42, true, false, false)]
    [InlineData(0, 42, true, false, false)]
    [InlineData(0, 0, true, false, false)]
    [InlineData(42, 42, true, true, false)]
    [InlineData(42, 0, false, true, false)]
    [InlineData(0, 0, false, true, true)]
    public void JoinedFateRequiresTheMatchingIdAndHonorsExplicitExclusion(
        int fate, int joined, bool fateOnly, bool excludeFates, bool allowed)
        => Assert.Equal(allowed, AutomaticHardTargetChooser.AllowsCandidate(
            (ushort)fate, (ushort)joined, fateOnly, excludeFates, 5f, 30f));

    [Fact]
    public void RankingPrefersEngagementThenDistanceThenStableIdentity()
    {
        Assert.True(AutomaticHardTargetChooser.IsPreferred((true, 20f, 12ul), (false, 5f, 2ul)));
        Assert.False(AutomaticHardTargetChooser.IsPreferred((false, 5f, 2ul), (true, 20f, 12ul)));
        Assert.True(AutomaticHardTargetChooser.IsPreferred((true, 5f, 12ul), (true, 20f, 2ul)));
        Assert.True(AutomaticHardTargetChooser.IsPreferred((true, 5f, 2ul), (true, 5f, 12ul)));
        Assert.False(AutomaticHardTargetChooser.IsPreferred((true, 5f, 12ul), (true, 5f, 2ul)));
    }

    [Fact]
    public unsafe void ChooserRanksBattleNpcsUsingNativeHostilityAndEngagement()
    {
        const ulong playerId = 99;
        var player = ActivationModeTests.Proxy<IPlayerCharacter>((method, _) => method.Name switch
        {
            "get_GameObjectId" => playerId,
            "get_Position" => Vector3.Zero,
            "get_IsDead" => false,
            "get_CurrentHp" => 100u,
            _ => throw new InvalidOperationException(method.Name),
        });
        Character neutral = default;
        Character idle = default;
        idle.CharacterData.IsHostile = true;
        Character engaged = idle;
        engaged.CharacterData.InCombat = true;
        engaged.TargetId = playerId;
        var chosen = Npc((nint)(&engaged), 3, 8f);
        IGameObject[] objects =
        [
            Npc((nint)(&neutral), 1, 1f),
            Npc((nint)(&idle), 2, 2f),
            Npc((nint)(&engaged), 4, 8f),
            chosen,
            Npc((nint)(&engaged), 5, 9f),
        ];
        var table = ActivationModeTests.Proxy<IObjectTable>((method, _) => method.Name == "GetEnumerator"
            ? ((IEnumerable<IGameObject>)objects).GetEnumerator()
            : throw new InvalidOperationException(method.Name));
        var tableProperty = typeof(Plugin).GetProperty("ObjectTable", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousTable = tableProperty.GetValue(null);
        try
        {
            tableProperty.SetValue(null, table);
            Assert.Same(chosen, AutomaticHardTargetChooser.Choose(player, 0, false, false, 10f, false));
            Assert.Null(AutomaticHardTargetChooser.Choose(player, 0, false, false, 1f, false));
        }
        finally
        {
            tableProperty.SetValue(null, previousTable);
        }
    }

    private static IBattleNpc Npc(nint address, uint entityId, float distance)
        => ActivationModeTests.Proxy<IBattleNpc>((method, _) => method.Name switch
        {
            "get_BattleNpcKind" => BattleNpcSubKind.Combatant,
            "get_Address" => address,
            "get_GameObjectId" => (ulong)entityId,
            "get_EntityId" => entityId,
            "get_IsTargetable" => true,
            "get_IsDead" => false,
            "get_CurrentHp" or "get_MaxHp" => 100u,
            "get_Position" => new Vector3(distance, 0f, 0f),
            _ => throw new InvalidOperationException(method.Name),
        });
}
