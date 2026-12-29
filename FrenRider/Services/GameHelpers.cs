using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;
using DalamudObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace FrenRider.Services;

internal readonly record struct CompanionSnapshot(byte Rank, byte Stars, uint CurrentXp,
    byte SkillPoints, byte DefenderLevel, byte AttackerLevel, byte HealerLevel);

/// <summary>
/// Static unsafe helpers for game state queries: inventory, status effects, item usage, companion.
/// </summary>
public static class GameHelpers
{
    internal static string? NativePrompt(uint row)
        => Plugin.DataManager?.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(row)?.Text.ToMacroString();

    internal static unsafe bool TryJump()
    {
        var manager = ActionManager.Instance();
        return manager != null && manager->UseAction(ActionType.GeneralAction, 2);
    }

    internal static unsafe long GetInventoryGil()
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? -1 : inventory->GetGil();
    }

    internal static unsafe int GetCompanionSupplyStock(int itemId)
    {
        if (!ChocoboPurchaseService.IsSupportedItem(itemId)) return -1;
        var inventory = InventoryManager.Instance();
        if (inventory == null) return -1;
        foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2,
            InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var container = inventory->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded || container->Size != 35) return -1;
        }
        return inventory->GetInventoryItemCount((uint)itemId, false);
    }
    private const float AetheryteSanctuaryFallbackDistance = 50.0f;
    private const float AetheryteSanctuaryFallbackDistanceSquared = AetheryteSanctuaryFallbackDistance * AetheryteSanctuaryFallbackDistance;

    // Well Fed status ID
    public const uint WellFedStatusId = 48;

    // Gysahl Greens item ID
    public const uint GysahlGreensItemId = 4868;
    private static readonly object ItemLookupLock = new();
    private static readonly Dictionary<uint, string> ItemNameCache = new();
    private static readonly Dictionary<string, (uint Id, string Name)> FoodLookupByName = new(StringComparer.OrdinalIgnoreCase);
    private static bool foodLookupLoaded;

    // Known food items in order of priority (least to most preferred) — matches Lua food_list
    public static readonly (uint Id, string Name)[] FoodList =
    {
        (4745,  "Orange Juice"),
        (12855, "Grilled Sweetfish"),
        (19816, "Popoto Soba"),
        (19822, "Grilled Turban"),
        (39872, "Baked Eggplant"),
        (44182, "Pineapple Orange Jelly"),
        (44178, "Moqecka"),
        (46003, "Mate Cookie"),
    };

    /// <summary>
    /// Get the count of an item in the player's inventory (NQ + HQ).
    /// </summary>
    public static unsafe int GetInventoryItemCount(uint itemId)
    {
        try
        {
            var im = InventoryManager.Instance();
            if (im == null) return 0;
            // NQ count + HQ count (isHq = true adds 1000000 offset internally)
            return GetInventoryItemCount(itemId, false) + GetInventoryItemCount(itemId, true);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"GetInventoryItemCount({itemId}) failed: {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// Get the exact NQ or HQ count of an item in the player's inventory.
    /// </summary>
    public static unsafe int GetInventoryItemCount(uint itemId, bool highQuality)
    {
        try
        {
            var im = InventoryManager.Instance();
            if (im == null) return 0;
            return im->GetInventoryItemCount(itemId, highQuality);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"GetInventoryItemCount({itemId}, HQ={highQuality}) failed: {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// Check if the player has a specific status effect. Returns remaining time in seconds (0 if not found).
    /// </summary>
    public static unsafe float GetStatusTimeRemaining(uint statusId)
    {
        try
        {
            var player = Plugin.ObjectTable.LocalPlayer;
            if (player == null) return 0f;

            var chara = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
            if (chara == null) return 0f;

            var sm = chara->GetStatusManager();
            if (sm == null) return 0f;

            for (var i = 0; i < sm->NumValidStatuses; i++)
            {
                var status = sm->Status[i];
                if (status.StatusId == statusId)
                    return status.RemainingTime;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"GetStatusTimeRemaining({statusId}) failed: {ex.Message}");
        }
        return 0f;
    }

    /// <summary>
    /// Use an item from inventory by item ID.
    /// Mirrors AutoDuty's approach: uses extraParam 65535 and checks for casting/occupied state.
    /// </summary>
    public static unsafe bool UseItem(uint itemId)
        => UseItem(itemId, highQuality: false);

    /// <summary>
    /// Use an item from inventory by item ID, optionally as HQ.
    /// HQ item actions use the base item row with the HQ action ID offset.
    /// </summary>
    public static unsafe bool UseItem(uint itemId, bool highQuality)
        => UseItem(itemId, highQuality, 0xE0000000);

    public static unsafe bool UseItem(uint itemId, bool highQuality, ulong targetId)
    {
        try
        {
            var player = Plugin.ObjectTable.LocalPlayer;
            if (player == null)
            {
                Plugin.Log.Warning($"UseItem({itemId}): LocalPlayer is null");
                return false;
            }

            // Check if player is casting
            if (player.IsCasting)
            {
                Plugin.Log.Debug($"UseItem({itemId}): Player is casting, skipping");
                return false;
            }

            // Check if player is occupied (in cutscene, etc)
            if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInQuestEvent] ||
                Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent] ||
                Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied33] ||
                Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39])
            {
                Plugin.Log.Debug($"UseItem({itemId}): Player is occupied, skipping");
                return false;
            }

            var am = ActionManager.Instance();
            if (am == null)
            {
                Plugin.Log.Warning($"UseItem({itemId}): ActionManager is null");
                return false;
            }

            var actionItemId = highQuality ? itemId + 1_000_000u : itemId;

            // Check if the action is ready
            var status = am->GetActionStatus(ActionType.Item, actionItemId, targetId);
            if (status != 0)
            {
                Plugin.Log.Debug($"UseItem({itemId}, HQ={highQuality}): ActionStatus={status}, not ready");
                return false;
            }

            // Use item with extraParam 65535 (required for item usage)
            var result = am->UseAction(ActionType.Item, actionItemId, targetId, extraParam: 65535);
            Plugin.Log.Information($"UseItem({itemId}, HQ={highQuality}): UseAction result={result}");
            return result;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"UseItem({itemId}, HQ={highQuality}) failed: {ex.Message}");
            return false;
        }
    }

    public static bool CanAutoDiscardNow(out string reason)
    {
        if (!IsMountedOrRiding())
        {
            reason = "not mounted or riding";
            return false;
        }

        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat])
        {
            reason = "in combat";
            return false;
        }

        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51])
        {
            reason = "between areas";
            return false;
        }

        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInQuestEvent]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied33]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene])
        {
            reason = "occupied or in cutscene";
            return false;
        }

        reason = "ready";
        return true;
    }

    public static bool IsMountedOrRiding()
    {
        return Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.RidingPillion];
    }

    public static bool IsMountedOrRidingOrMounting()
    {
        return IsMountedOrRiding()
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounting71];
    }

    public static bool TryGetMountedOrRidingOrMountingBlocker(out string reason)
    {
        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounting71])
        {
            reason = "mounting";
            return true;
        }

        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.RidingPillion])
        {
            reason = "riding pillion";
            return true;
        }

        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted])
        {
            reason = "mounted";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    public static unsafe bool CanUseMountActionNow(out string reason)
    {
        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.RidingPillion])
        {
            reason = "already mounted";
            return false;
        }

        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounting71])
        {
            reason = "already mounting";
            return false;
        }

        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat])
        {
            reason = "in combat";
            return false;
        }

        if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]
            || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51])
        {
            reason = "between areas";
            return false;
        }

        try
        {
            var am = ActionManager.Instance();
            if (am == null)
            {
                reason = "ActionManager unavailable";
                return false;
            }

            var status = am->GetActionStatus(ActionType.GeneralAction, 9);
            if (status != 0)
            {
                reason = $"mount action unavailable (status={status})";
                return false;
            }
        }
        catch (Exception ex)
        {
            reason = $"mount action check failed: {ex.Message}";
            return false;
        }

        reason = "ready";
        return true;
    }

    /// <summary>
    /// Uses the API15 ClientStructs UseActionLocation wrapper. Phoenix Down recovery
    /// temporarily gates competing actions at this native boundary.
    /// </summary>
    public static unsafe bool TryUseActionLocation(
        ActionType actionType,
        uint actionId,
        ulong targetId = 0xE0000000,
        Vector3? targetPosition = null,
        uint itemLocation = 0xFFFF,
        bool quiet = false)
    {
        try
        {
            var actionManager = ActionManager.Instance();
            if (actionManager == null)
            {
                if (!quiet)
                    Plugin.Log.Warning($"TryUseActionLocation({actionType}, {actionId}): ActionManager is null");
                return false;
            }

            if (targetPosition.HasValue)
            {
                var position = targetPosition.Value;
                return actionManager->UseActionLocation(actionType, actionId, targetId, &position, itemLocation);
            }

            return actionManager->UseActionLocation(actionType, actionId, targetId, null, itemLocation);
        }
        catch (Exception ex)
        {
            if (!quiet)
                Plugin.Log.Error($"TryUseActionLocation({actionType}, {actionId}) failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Read non-identifying companion progression for the current character.
    /// </summary>
    internal static unsafe bool TryReadCompanion(out CompanionSnapshot snapshot)
    {
        snapshot = default;
        if (Plugin.ObjectTable.LocalPlayer is null) return false;
        var state = UIState.Instance();
        if (state == null) return false;
        ref var companion = ref state->Buddy.CompanionInfo;
        // Native order is Defender, Attacker, Healer. Do not infer learned skills
        // or spending eligibility from points/levels alone.
        snapshot = new(companion.Rank, companion.Stars, companion.CurrentXP, companion.SkillPoints,
            companion.Levels[0], companion.Levels[1], companion.Levels[2]);
        return true;
    }

    internal static unsafe bool TryLearnCompanionSkill(CompanionSnapshot expected, ChocoboSkillStep step)
    {
        if (!TryReadCompanion(out var actual) || actual != expected
            || actual.Rank is < 1 or > 20
            || !ChocoboSkillPlan.TryGetNext(actual, new[] { step.Tree }, out var next) || next != step)
            return false;
        var manager = RaptureAtkUnitManager.Instance();
        var dialog = manager == null ? null : manager->GetAddonByName("SelectYesno");
        if (dialog != null && dialog->IsVisible) return false;
        if (!TryGetCompanionSkillPrompt(step, out _)) return false;
        var skills = ChocoboExplorationService.GetReadySkillsChild();
        if (skills == null) return false;
        var treeNodeId = step.Tree switch
        {
            ChocoboSkillTree.Defender => 6u,
            ChocoboSkillTree.Attacker => 8u,
            ChocoboSkillTree.Healer => 7u,
            _ => 0u,
        };
        var column = skills->GetComponentByNodeId(treeNodeId);
        if (column == null || column->UldManager.NodeList == null) return false;
        AtkResNode* candidate = null;
        for (var i = 0; i < Math.Min((int)column->UldManager.NodeListCount, 64); i++)
        {
            var node = column->UldManager.NodeList[i];
            if (node == null || !node->IsVisible() || (node->NodeFlags & NodeFlags.Enabled) == 0) continue;
            var component = node->GetAsAtkComponentNode();
            if (component == null || component->Component == null
                || component->Component->GetComponentType() != ComponentType.Button) continue;
            var button = (AtkComponentButton*)component->Component;
            if (!button->IsEnabled) continue;
            var costNode = button->UldManager.SearchNodeById(5);
            var text = costNode == null ? null : costNode->GetAsAtkTextNode();
            if (text == null || !costNode->IsVisible() || !text->NodeText.StringPtr.HasValue
                || text->NodeText.BufUsed is < 1 or > 64 || text->NodeText.BufSize < text->NodeText.BufUsed) continue;
            var cost = Dalamud.Game.Text.SeStringHandling.SeString.Parse(text->NodeText.AsSpan()).TextValue;
            if (cost != step.Cost.ToString(System.Globalization.CultureInfo.InvariantCulture)) continue;
            if (candidate != null) return false; // Ambiguous controls must never choose a skill.
            candidate = node;
        }
        if (candidate == null) return false;
        var evt = candidate->AtkEventManager.Event;
        for (var i = 0; evt != null && i < 8; i++, evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener == null
                || evt->Target != (AtkEventTarget*)candidate
                || (evt->State.StateFlags & AtkEventStateFlags.IsGlobalEvent) != 0) continue;
            AtkEventData input = default;
            evt->Listener->ReceiveEvent(evt->State.EventType, checked((int)evt->Param), evt, &input);
            return true; // Dispatch only; exact confirmation and progression are checked by the service.
        }
        return false;
    }

    internal static unsafe bool TryReadCompanionFood(uint itemId, out CompanionFoodSnapshot snapshot)
    {
        snapshot = default;
        var normal = itemId switch
        {
            7894 => 536u,
            7895 => 538u,
            7897 => 540u,
            7898 => 542u,
            7900 => 544u,
            _ => 0u,
        };
        if (normal == 0) return false;
        var local = Plugin.ObjectTable.LocalPlayer;
        var state = UIState.Instance();
        var characters = FFXIVClientStructs.FFXIV.Client.Game.Character.CharacterManager.Instance();
        if (local == null || state == null || characters == null) return false;
        var stock = GetInventoryItemCount(itemId, highQuality: false);
        var buddy = characters->LookupBuddyByOwnerObject(
            (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)local.Address);
        var member = state->Buddy.CompanionInfo.Companion;
        if (buddy == null || member == null || buddy->EntityId is 0 or 0xE0000000
            || buddy->EntityId != member->EntityId || state->Buddy.CompanionInfo.TimeLeft <= 0
            || state->Buddy.CompanionInfo.Mounted)
        { snapshot = new(0, stock, 0); return true; }
        byte holders = 0;
        var playerStatuses = ((FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)local.Address)->GetStatusManager();
        var buddyStatuses = buddy->GetStatusManager();
        if (playerStatuses != null && (playerStatuses->HasStatus(normal) || playerStatuses->HasStatus(normal + 1))) holders |= 1;
        if (buddyStatuses != null && (buddyStatuses->HasStatus(normal) || buddyStatuses->HasStatus(normal + 1))) holders |= 2;
        if (member->StatusManager.HasStatus(normal) || member->StatusManager.HasStatus(normal + 1)) holders |= 4;
        snapshot = new(buddy->EntityId, stock, holders);
        return true;
    }

    internal static unsafe bool TryFeedCompanion(uint itemId, CompanionFoodSnapshot expected)
    {
        var manager = RaptureAtkUnitManager.Instance();
        var dialog = manager == null ? null : manager->GetAddonByName("SelectYesno");
        if (manager == null || (dialog != null && dialog->IsVisible)) return false;
        var player = Plugin.ObjectTable.LocalPlayer;
        return player != null && expected.BuddyEntityId != 0 && expected.Stock > 0 && expected.EffectHolders == 0
            && TryReadCompanionFood(itemId, out var current) && current == expected
            && UseItem(itemId, highQuality: false, player.GameObjectId);
    }

    internal static bool TryGetCompanionSkillPrompt(ChocoboSkillStep step, out string prompt)
    {
        prompt = "";
        var language = Plugin.ClientState.ClientLanguage;
        var skill = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.BuddySkill>(language)?.GetRowOrDefault((uint)step.Level);
        if (!skill.HasValue || skill.Value.BuddyLevel != step.Level) return false;
        var reference = step.Tree switch
        {
            ChocoboSkillTree.Defender => skill.Value.Defender.RowId,
            ChocoboSkillTree.Attacker => skill.Value.Attacker.RowId,
            ChocoboSkillTree.Healer => skill.Value.Healer.RowId,
            _ => 0u,
        };
        if (reference == 0) return false;
        Lumina.Text.ReadOnly.ReadOnlySeString name;
        if (skill.Value.IsActive)
        {
            var action = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>(language)?.GetRowOrDefault(reference);
            if (!action.HasValue) return false;
            name = action.Value.Name;
        }
        else
        {
            var trait = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Trait>(language)?.GetRowOrDefault(reference);
            if (!trait.HasValue) return false;
            name = trait.Value.Name;
        }
        if (string.IsNullOrWhiteSpace(name.ExtractText())) return false;
        var evaluator = ECommons.DalamudServices.Svc.SeStringEvaluator;
        if (evaluator == null) return false;
        // Native Addon4974 binds lstr1 to the skill name and lnum2 to its point cost.
        var parameters = new Dalamud.Game.Text.Evaluator.SeStringParameter[] { name, (uint)step.Cost };
        prompt = evaluator.EvaluateFromAddon(4974u, parameters, language).ExtractText();
        return !string.IsNullOrWhiteSpace(prompt);
    }

    internal static unsafe ChocoboSkillConfirmationResult RespondCompanionSkillConfirmation(
        CompanionSnapshot before, ChocoboSkillStep step, bool accept = true)
    {
        var manager = RaptureAtkUnitManager.Instance();
        var dialog = manager == null ? null : (AddonSelectYesno*)manager->GetAddonByName("SelectYesno");
        if (dialog == null || !dialog->IsVisible || !dialog->IsReady)
            return ChocoboSkillConfirmationResult.Waiting;
        var id = dialog->Id;
        if (!TryGetCompanionSkillPrompt(step, out var expected)
            || !TryReadSelectYesnoPrompt(out var actual) || !string.Equals(actual, expected, StringComparison.Ordinal))
            return ChocoboSkillConfirmationResult.Rejected;
        if (!TryReadCompanion(out var state) || state != before)
            return ChocoboSkillConfirmationResult.Rejected;
        if (manager->GetAddonByName("SelectYesno") != (AtkUnitBase*)dialog || dialog->Id != id)
            return ChocoboSkillConfirmationResult.Rejected;
        var button = accept ? dialog->YesButton : dialog->NoButton;
        if (button == null || !button->IsEnabled) return ChocoboSkillConfirmationResult.Waiting;
        var value = new AtkValue { Type = AtkValueType.Int, Int = accept ? 0 : 1 };
        dialog->FireCallback(1, &value, true);
        return ChocoboSkillConfirmationResult.Accepted;
    }

    internal static unsafe bool TryOpenCompanionWindow()
    {
        if (Plugin.ObjectTable.LocalPlayer is null) return false;
        LogCompanionWindowLifecycle("before-show");
        var agent = GetCompanionAgent();
        if (agent == null) return false;
        try
        {
            agent->Show();
            return true; // Dispatch only; native window acceptance is observed in-game.
        }
        finally { LogCompanionWindowLifecycle("after-show"); }
    }

    internal static unsafe AgentInterface* GetCompanionAgent()
    {
        var module = AgentModule.Instance();
        return module == null ? null : module->GetAgentByInternalId(AgentId.Buddy);
    }

    internal static unsafe bool TryHideCompanionWindow(uint expectedAddonId)
    {
        LogCompanionWindowLifecycle("before-hide");
        if (Plugin.ObjectTable.LocalPlayer is null) return false;
        var agent = GetCompanionAgent();
        var manager = RaptureAtkUnitManager.Instance();
        var addon = manager == null ? null : manager->GetAddonByName("Buddy");
        if (expectedAddonId == 0 || agent == null || addon == null
            || !addon->IsVisible || !addon->IsReady || addon->Id != expectedAddonId
            || !agent->IsAgentActive() || agent->GetAddonId() != expectedAddonId)
            return false;
        try
        {
            agent->Hide();
            return true; // Dispatch only; immediate readback may still be transitioning.
        }
        finally { LogCompanionWindowLifecycle("after-hide"); }
    }

    private static unsafe void LogCompanionWindowLifecycle(string phase)
    {
        try
        {
            var agent = GetCompanionAgent();
            var manager = RaptureAtkUnitManager.Instance();
            var addon = manager == null ? null : manager->GetAddonByName("Buddy");
            var agentActive = agent != null && agent->IsAgentActive();
            var agentAddonId = agent == null ? 0u : agent->GetAddonId();
            var agentReady = agent != null && agent->IsAddonReady();
            var visible = addon != null && addon->IsVisible;
            Plugin.Log.Information($"[FrenRider][ChocoboProbe] lifecycle phase={phase}; agent-present={agent != null}; agent-active={agentActive}; agent-addon-id={agentAddonId}; agent-ready={agentReady}; buddy-present={addon != null}; buddy-id={(addon == null ? 0u : addon->Id)}; buddy-visible={visible}; buddy-ready={addon != null && addon->IsReady}; hidden-active={agentActive && !visible}");
            if (phase == "before-show" && agentActive && !visible)
                Plugin.Log.Information("[FrenRider][ChocoboProbe] existing Buddy agent is active while its window is not visible; Show request only, no reset requested");
        }
        catch (Exception ex)
        {
            Plugin.Log.Information($"[FrenRider][ChocoboProbe] lifecycle phase={phase}; diagnostic-unavailable={ex.GetType().Name}");
        }
    }

    /// <summary>
    /// Get companion (chocobo buddy) time remaining in seconds.
    /// Returns 0 if no companion is active or if in sanctuary.
    /// </summary>
    public static unsafe float GetBuddyTimeRemaining()
    {
        try
        {
            var uiState = UIState.Instance();
            if (uiState == null) return 0f;
            return uiState->Buddy.CompanionInfo.TimeLeft;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"GetBuddyTimeRemaining() failed: {ex.Message}");
            return 0f;
        }
    }

    /// <summary>
    /// Check if the player is in a sanctuary (rest area where you can't summon companion).
    /// Uses ActionManager to check if Mount general action is available — if not, we're in sanctuary.
    /// General Action ID 9 = Mount.
    /// Also allows ADS NPC no-inn repair near Aetheryte/Aethernet objects.
    /// </summary>
    public static unsafe bool IsInSanctuary()
    {
        try
        {
            var am = ActionManager.Instance();
            if (am == null) return true; // Assume sanctuary if we can't check

            // If mount action is available (status 0), we're NOT in sanctuary
            var status = am->GetActionStatus(ActionType.GeneralAction, 9);
            return status != 0 || IsNearAetheryteOrAethernet();
        }
        catch
        {
            return true;
        }
    }

    private static bool IsNearAetheryteOrAethernet()
    {
        try
        {
            var player = Plugin.ObjectTable.LocalPlayer;
            if (player == null) return false;

            var playerPosition = player.Position;
            foreach (var obj in Plugin.ObjectTable)
            {
                if (obj == null || !IsAetheryteOrAethernet(obj))
                    continue;

                if (Vector3.DistanceSquared(playerPosition, obj.Position) <= AetheryteSanctuaryFallbackDistanceSquared)
                    return true;
            }
        }
        catch
        {
            // Keep old sanctuary heuristic behavior if object-table proximity cannot be read.
        }

        return false;
    }

    private static bool IsAetheryteOrAethernet(IGameObject obj)
    {
        if (obj.ObjectKind == DalamudObjectKind.Aetheryte)
            return true;

        var name = obj.Name.TextValue;
        return !string.IsNullOrEmpty(name) &&
               (name.Contains("Aetheryte", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Aethernet", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Look up a food item ID by name using Lumina game data.
    /// Returns 0 if not found.
    /// </summary>
    public static uint LookupFoodItemId(string foodName)
        => LookupFoodItem(foodName).Id;

    /// <summary>
    /// Look up a food item by exact name using Lumina meal rows.
    /// </summary>
    public static (uint Id, string Name) LookupFoodItem(string foodName)
    {
        if (string.IsNullOrWhiteSpace(foodName)) return (0, "");

        try
        {
            var trimmedName = foodName.Trim();
            lock (ItemLookupLock)
            {
                EnsureFoodLookupLoadedLocked();
                return FoodLookupByName.TryGetValue(trimmedName, out var food)
                    ? food
                    : (0, "");
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"LookupFoodItemId(\"{foodName}\") failed: {ex.Message}");
        }
        return (0, "");
    }

    private static void EnsureFoodLookupLoadedLocked()
    {
        if (foodLookupLoaded)
            return;

        var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        if (sheet == null)
            return;

        foreach (var row in sheet)
        {
            if (row.ItemUICategory.RowId != 46)
                continue;

            var name = row.Name.ToString();
            if (!string.IsNullOrEmpty(name) && !FoodLookupByName.ContainsKey(name))
            {
                FoodLookupByName[name] = (row.RowId, name);
                ItemNameCache.TryAdd(row.RowId, name);
            }
        }

        foodLookupLoaded = true;
    }

    /// <summary>
    /// Look up any item display name by item ID.
    /// </summary>
    public static string LookupItemName(uint itemId)
    {
        if (itemId == 0) return "";

        try
        {
            lock (ItemLookupLock)
            {
                if (ItemNameCache.TryGetValue(itemId, out var cachedName))
                    return cachedName;

                var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
                if (sheet == null)
                    return "";

                if (sheet.TryGetRow(itemId, out var item))
                {
                    var name = item.Name.ToString();
                    ItemNameCache[itemId] = name;
                    return name;
                }

                ItemNameCache[itemId] = "";
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"LookupItemName({itemId}) failed: {ex.Message}");
        }

        return "";
    }

    /// <summary>
    /// Search inventory for the best available food from the food list.
    /// Returns item ID, name, exact quality, and count, or zero values if none found.
    /// </summary>
    public static (uint Id, string Name, bool HighQuality, int Count) FindBestAvailableFood()
    {
        // Search from end (highest priority) to start
        for (var i = FoodList.Length - 1; i >= 0; i--)
        {
            var nqCount = GetInventoryItemCount(FoodList[i].Id, highQuality: false);
            if (nqCount > 0)
                return (FoodList[i].Id, FoodList[i].Name, false, nqCount);

            var hqCount = GetInventoryItemCount(FoodList[i].Id, highQuality: true);
            if (hqCount > 0)
                return (FoodList[i].Id, FoodList[i].Name, true, hqCount);
        }
        return (0, "", false, 0);
    }

    /// <summary>
    /// Check if the player is alive (HP > 0).
    /// </summary>
    public static bool IsPlayerAlive()
    {
        var player = Plugin.ObjectTable.LocalPlayer;
        if (player == null) return false;
        return player.CurrentHp > 0;
    }

    /// <summary>
    /// Check if any equipped gear needs repair (below specified condition percentage).
    /// </summary>
    public static bool NeedsRepair(int conditionPercent = 0)
        => TryGetEquippedGearNeedsRepair(conditionPercent, out var needsRepair) && needsRepair;

    internal static unsafe bool TryGetEquippedGearNeedsRepair(int conditionPercent, out bool needsRepair)
    {
        needsRepair = false;
        try
        {
            var thresholdPercent = Math.Clamp(conditionPercent, 0, 100);
            var thresholdRaw = (uint)(thresholdPercent * 300);

            var im = InventoryManager.Instance();
            if (im == null) return false;

            // Check equipped gear slots
            var equippedContainer = im->GetInventoryContainer(InventoryType.EquippedItems);
            if (equippedContainer == null || !equippedContainer->IsLoaded
                || equippedContainer->Items == null || equippedContainer->Size <= 0) return false;

            for (var i = 0; i < equippedContainer->Size; i++)
            {
                var item = equippedContainer->GetInventorySlot(i);
                if (item == null) return false;
                if (item->ItemId == 0) continue;

                // InventoryItem.Condition is scaled 0..30000, where 30000 is 100%.
                if (item->Condition < thresholdRaw)
                {
                    needsRepair = true;
                    return true;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"NeedsRepair({conditionPercent}) failed: {ex.Message}");
            return false;
        }
    }

    public static unsafe bool TryReadSelectYesnoPrompt(out string dialogText)
    {
        dialogText = string.Empty;

        try
        {
            nint addonPtr = Plugin.GameGui.GetAddonByName("SelectYesno", 1);
            if (addonPtr == 0)
                return false;

            var addon = (AddonSelectYesno*)addonPtr;
            if (!addon->AtkUnitBase.IsVisible)
                return false;

            var promptNode = addon->PromptText;
            if (promptNode == null)
                return false;

            var textPtr = promptNode->NodeText.StringPtr;
            if (!textPtr.HasValue)
                return false;

            var promptSe = MemoryHelper.ReadSeStringNullTerminated(new IntPtr(textPtr));
            dialogText = promptSe.TextValue;
            return !string.IsNullOrWhiteSpace(dialogText);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"[YES/NO] TryReadSelectYesnoPrompt failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Click Yes on SelectYesno dialog if visible.
    /// Dispatches the SelectYesno response callback.
    /// </summary>
    public static bool ClickYesIfVisible(bool logClick = true, bool requireEnabled = false)
        => ClickSelectYesnoButtonIfVisible(0, "Yes", logClick, requireEnabled);

    /// <summary>
    /// Click No on SelectYesno dialog if visible.
    /// Dispatches the SelectYesno response callback.
    /// </summary>
    public static bool ClickNoIfVisible(bool logClick = true)
        => ClickSelectYesnoButtonIfVisible(1, "No", logClick);

    private static unsafe bool ClickSelectYesnoButtonIfVisible(int buttonIndex, string buttonLabel, bool logClick, bool requireEnabled = false)
    {
        try
        {
            nint addonPtr = Plugin.GameGui.GetAddonByName("SelectYesno", 1);
            if (addonPtr == 0)
                return false;

            var addon = (AtkUnitBase*)addonPtr;
            if (!addon->IsVisible)
                return false;

            if (requireEnabled)
            {
                var yesNo = (AddonSelectYesno*)addonPtr;
                if (!addon->IsReady || yesNo->YesButton == null || !yesNo->YesButton->IsEnabled)
                    return false;
            }

            var atkValues = stackalloc AtkValue[1];
            atkValues[0] = default;
            atkValues[0].Type = AtkValueType.Int;
            atkValues[0].Int = buttonIndex;

            addon->FireCallback(1, atkValues, true);
            if (logClick)
                Plugin.Log.Information($"[YES/NO] Dispatched {buttonLabel} on SelectYesno dialog");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"[YES/NO] Click{buttonLabel}IfVisible failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Interact with a targeted game object via TargetSystem.
    /// Sets the Dalamud target first, then calls TargetSystem.InteractWithObject.
    /// Ported from LootGoblin's proven interaction pattern.
    /// </summary>
    public static unsafe bool InteractWithObject(IGameObject obj)
    {
        try
        {
            Plugin.Log.Information($"[INTERACT] Starting interaction with {obj.Name.TextValue} (Address: {obj.Address:X})");

            Plugin.TargetManager.Target = obj;

            var ts = FFXIVClientStructs.FFXIV.Client.Game.Control.TargetSystem.Instance();
            if (ts == null)
            {
                Plugin.Log.Error("[INTERACT] TargetSystem.Instance() returned null");
                return false;
            }

            var gameObjPtr = (GameObject*)obj.Address;
            if (gameObjPtr == null)
            {
                Plugin.Log.Error($"[INTERACT] Failed to cast GameObject* from address {obj.Address:X}");
                return false;
            }

            Plugin.Log.Information($"[INTERACT] Calling TargetSystem.InteractWithObject for {obj.Name.TextValue}");
            ts->InteractWithObject(gameObjPtr, true);
            Plugin.Log.Information($"[INTERACT] InteractWithObject called successfully for {obj.Name.TextValue} at {obj.Position}");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"[INTERACT] InteractWithObject failed: {ex.Message}\n{ex.StackTrace}");
            return false;
        }
    }

    /// <summary>
    /// Use the Repair general action (self-repair with dark matter).
    /// General Action 6 = Repair.
    /// </summary>
    public static unsafe bool UseRepairAction()
    {
        try
        {
            var player = Plugin.ObjectTable.LocalPlayer;
            if (player == null)
            {
                Plugin.Log.Warning("UseRepairAction: LocalPlayer is null");
                return false;
            }

            // Check if player is casting
            if (player.IsCasting)
            {
                Plugin.Log.Debug("UseRepairAction: Player is casting, skipping");
                return false;
            }

            // Check if player is occupied
            if (Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInQuestEvent] ||
                Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent] ||
                Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied33] ||
                Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39])
            {
                Plugin.Log.Debug("UseRepairAction: Player is occupied, skipping");
                return false;
            }

            var am = ActionManager.Instance();
            if (am == null)
            {
                Plugin.Log.Warning("UseRepairAction: ActionManager is null");
                return false;
            }

            // Use General Action 6 (Repair)
            var result = am->UseAction(ActionType.GeneralAction, 6);
            Plugin.Log.Information($"UseRepairAction: UseAction result={result}");
            return result;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"UseRepairAction failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Check if a UI addon is currently visible.
    /// Pattern from LootGoblin GameHelpers.
    /// </summary>
    public static unsafe bool IsAddonVisible(string addonName)
    {
        try
        {
            var addon = RaptureAtkUnitManager.Instance()->GetAddonByName(addonName);
            return addon != null && addon->IsVisible;
        }
        catch
        {
            return false;
        }
    }

    internal static bool CanDispatchChatCommand(string command, Func<string, bool> isPluginLoaded,
        Func<string, bool> isCommandRegistered)
    {
        var commandName = GetChatCommandName(command);
        if (commandName.Equals("/rotation", StringComparison.OrdinalIgnoreCase))
            return isPluginLoaded("RotationSolver") && isCommandRegistered("/rotation");
        if (commandName.Equals("/cbt", StringComparison.OrdinalIgnoreCase))
            return isPluginLoaded("Automaton") && isCommandRegistered("/cbt");
        return true;
    }

    private static ReadOnlySpan<char> GetChatCommandName(string command)
    {
        var name = command.AsSpan().TrimStart();
        var argumentStart = name.IndexOfAny(' ', '\t');
        return argumentStart >= 0 ? name[..argumentStart] : name;
    }

    /// <summary>
    /// Send a slash command through the game chat path.
    /// </summary>
    public static unsafe bool SendChatCommand(string command, string logPrefix)
    {
        try
        {
            if (!CanDispatchChatCommand(command,
                    static internalName => Plugin.PluginInterface.InstalledPlugins.Any(plugin =>
                        plugin.IsLoaded && plugin.InternalName == internalName),
                    static commandName => Plugin.CommandManager.Commands.ContainsKey(commandName)))
                return false;

            var name = GetChatCommandName(command);
            if (name.Equals("/rotation", StringComparison.OrdinalIgnoreCase) || name.Equals("/cbt", StringComparison.OrdinalIgnoreCase))
                return Plugin.CommandManager.ProcessCommand(command.TrimStart());

            var uiModule = UIModule.Instance();
            if (uiModule == null)
            {
                Plugin.Log.Error($"{logPrefix} command failed [{command}]: UIModule null");
                return false;
            }

            var bytes = Encoding.UTF8.GetBytes(command);
            var utf8String = Utf8String.FromSequence(bytes);
            uiModule->ProcessChatBoxEntry(utf8String, nint.Zero);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"{logPrefix} command failed [{command}]: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Click a verified button node on a visible addon.
    /// </summary>
    public static bool ClickAddonButton(string addonName, int nodeListIndex)
    {
        return ClickAddonButton(addonName, nodeListIndex, out _);
    }

    /// <summary>
    /// Click a verified button node on a visible addon, returning a short reason when no click fires.
    /// </summary>
    public static bool ClickAddonButton(string addonName, int nodeListIndex, out string failureReason)
    {
        var diagnostic = TryClickAddonButtonDetailed(addonName, nodeListIndex);
        failureReason = diagnostic.FailureReason;
        return diagnostic.Result;
    }

    public sealed class AddonButtonClickDiagnostic
    {
        public int NodeListIndex { get; set; }
        public bool AddonVisible { get; set; }
        public int NodeCount { get; set; } = -1;
        public bool NodePresent { get; set; }
        public bool EventPresent { get; set; }
        public string EventParam { get; set; } = "n/a";
        public bool Result { get; set; }
        public string FailureReason { get; set; } = "";

        public string ToLogString()
        {
            var failure = string.IsNullOrEmpty(FailureReason) ? "none" : FailureReason;
            return $"addonVisible={BoolText(AddonVisible)}; nodeCount={NodeCount}; node{NodeListIndex}Present={BoolText(NodePresent)}; eventPresent={BoolText(EventPresent)}; eventParam={EventParam}; result={BoolText(Result)}; failureReason={failure}";
        }

        private static string BoolText(bool value) => value ? "true" : "false";
    }

    public static unsafe AddonButtonClickDiagnostic TryClickAddonButtonDetailed(string addonName, int nodeListIndex)
    {
        var diagnostic = new AddonButtonClickDiagnostic
        {
            NodeListIndex = nodeListIndex,
        };

        try
        {
            if (nodeListIndex < 0)
            {
                diagnostic.FailureReason = "node index out of range";
                return diagnostic;
            }

            var unitManager = RaptureAtkUnitManager.Instance();
            if (unitManager == null)
            {
                diagnostic.FailureReason = "unit manager not found";
                return diagnostic;
            }

            var addon = unitManager->GetAddonByName(addonName);
            if (addon == null)
            {
                diagnostic.FailureReason = "addon not found";
                return diagnostic;
            }

            diagnostic.AddonVisible = addon->IsVisible;
            diagnostic.NodeCount = (int)addon->UldManager.NodeListCount;

            if (!addon->IsVisible)
            {
                diagnostic.FailureReason = "addon hidden";
                return diagnostic;
            }

            if (nodeListIndex >= diagnostic.NodeCount)
            {
                diagnostic.FailureReason = "node index out of range";
                return diagnostic;
            }

            var node = addon->UldManager.NodeList[nodeListIndex];
            diagnostic.NodePresent = node != null;
            if (node == null)
            {
                diagnostic.FailureReason = "node null";
                return diagnostic;
            }

            var evt = node->AtkEventManager.Event;
            diagnostic.EventPresent = evt != null;
            if (evt == null)
            {
                diagnostic.FailureReason = "event null";
                return diagnostic;
            }

            diagnostic.EventParam = evt->Param.ToString();
            addon->ReceiveEvent((AtkEventType)25, (int)evt->Param, evt);
            diagnostic.Result = true;
            return diagnostic;
        }
        catch (Exception ex)
        {
            diagnostic.FailureReason = $"exception: {ex.Message}";
            Plugin.Log.Error($"ClickAddonButton({addonName}, {nodeListIndex}) failed: {ex.Message}");
            return diagnostic;
        }
    }

    /// <summary>
    /// Fire a callback on a named addon with variable arguments.
    /// Pattern from LootGoblin GameHelpers.
    /// SND equivalent: /callback AddonName true/false arg1 arg2 ...
    /// </summary>
    public static unsafe bool TryFireAddonCallback(string addonName, bool updateState, out string failureReason, params object[] args)
    {
        failureReason = "";

        try
        {
            var unitManager = RaptureAtkUnitManager.Instance();
            if (unitManager == null)
            {
                failureReason = "addon not found";
                return false;
            }

            var addon = unitManager->GetAddonByName(addonName);
            if (addon == null)
            {
                failureReason = "addon not found";
                return false;
            }

            if (!addon->IsVisible)
            {
                failureReason = "addon hidden";
                return false;
            }

            var atkValues = new AtkValue[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                if (!TryCreateAtkValue(args[i], out atkValues[i]))
                {
                    failureReason = "unsupported arg type";
                    return false;
                }
            }

            fixed (AtkValue* ptr = atkValues)
            {
                addon->FireCallback((uint)atkValues.Length, ptr, updateState);
            }

            return true;
        }
        catch (Exception ex)
        {
            failureReason = $"exception: {ex.Message}";
            Plugin.Log.Error($"[Callback] Failed for '{addonName}': {ex.Message}");
            return false;
        }
    }

    public static unsafe void FireAddonCallback(string addonName, bool updateState, params object[] args)
    {
        if (TryFireAddonCallback(addonName, updateState, out var failureReason, args))
        {
            Plugin.Log.Information($"[Callback] Fired on '{addonName}' with {args.Length} args, updateState={updateState}");
            return;
        }

        if (failureReason is "addon not found" or "addon hidden")
        {
            Plugin.Log.Warning($"[Callback] Addon '{addonName}' not found or not visible");
            return;
        }

        Plugin.Log.Error($"[Callback] Failed for '{addonName}': {failureReason}");
    }

    private static bool TryCreateAtkValue(object arg, out AtkValue atkValue)
    {
        atkValue = default;
        switch (arg)
        {
            case int intVal:
                atkValue.Type = AtkValueType.Int;
                atkValue.Int = intVal;
                return true;
            case uint uintVal:
                atkValue.Type = AtkValueType.UInt;
                atkValue.UInt = uintVal;
                return true;
            case bool boolVal:
                atkValue.Type = AtkValueType.Bool;
                atkValue.Byte = (byte)(boolVal ? 1 : 0);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Get remaining time for the current duty in seconds, or 0 if unavailable.
    /// Mirrors the EventFramework lookup already used elsewhere in this workspace.
    /// </summary>
    public static unsafe float GetDutyRemainingTime()
    {
        try
        {
            var eventFramework = EventFramework.Instance();
            if (eventFramework == null)
                return 0f;

            var instanceContentDirector = eventFramework->GetInstanceContentDirector();
            if (instanceContentDirector == null || !instanceContentDirector->HasTimer())
                return 0f;

            return instanceContentDirector->ContentTimeLeft;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"GetDutyRemainingTime failed: {ex.Message}");
            return 0f;
        }
    }

}
