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
    [InlineData(true, 0, "BMR", ZoneType.Overworld, false, false)]
    [InlineData(true, 2, "GodMod", ZoneType.Duty, true, false)]
    [InlineData(true, 1, "VBM", ZoneType.Duty, true, false)]
    [InlineData(true, 1, "Unknown", ZoneType.Overworld, false, false)]
    [InlineData(true, 1, "BMR", ZoneType.Duty, false, false)]
    [InlineData(true, 1, "BMR", ZoneType.Overworld, true, false)]
    [InlineData(true, 1, "GodMod", ZoneType.DeepDungeon, true, false)]
    [InlineData(true, 1, "GodMod", ZoneType.Foray, false, false)]
    [InlineData(true, 1, "BMR", ZoneType.Town, false, false)]
    public void AdmissionRequiresOptInAiOffSupportedProviderAndOrdinaryZone(
        bool enabled, int aiMode, string provider, ZoneType zone, bool inDuty, bool allowed)
        => Assert.Equal(allowed, CombatService.CanUseAutomaticTargetFilter(enabled, aiMode, provider, zone, inDuty));

    [Theory]
    [InlineData("BossMod.Autorotation.xan.SCH", true)]
    [InlineData("BossMod.Autorotation.xan.HealerAI", true)]
    [InlineData("BossMod.Autorotation.MiscAI.NormalMovement", true)]
    [InlineData("BossMod.Autorotation.MiscAI.AutoTarget", false)]
    [InlineData("BossMod.Autorotation.MiscAI.PassiveAggressive", false)]
    [InlineData("BossMod.Autorotation.xan.TankAI", false)]
    [InlineData("BossMod.Autorotation.akechi.AkechiPLD", false)]
    [InlineData("External.Autorotation.SCH", false)]
    [InlineData(null, false)]
    public void OnlyReviewedTargetNeutralModulesAreAdmitted(string? module, bool allowed)
        => Assert.Equal(allowed, AutorotIpcService.IsTargetNeutralModule(module));

    [Theory]
    [InlineData(30f, 30f, true)]
    [InlineData(30.01f, 30f, false)]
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
