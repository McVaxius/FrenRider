using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FrenRider.Models;

namespace FrenRider.Services;

/// <summary>
/// Automatically clicks Yes on specific dialog types when FrenRider is enabled.
/// Handles Raise offers, Teleport offers, and Party Invites.
/// </summary>
public class AutoYesService : IDisposable
{
    private readonly Plugin plugin;
    private readonly IPluginLog log;
    private readonly ICondition condition;
    private readonly Func<CharacterConfig?> getConfig;
    private readonly Func<string?> readPrompt;
    private readonly Func<bool> clickYes;
    private string handledRaiseDialog = string.Empty;
    private DateTime lastRaiseAcceptedTime = DateTime.MinValue;
    public bool RaiseOfferActive { get; private set; }
    
    private readonly Dictionary<string, string> autoYesPatterns = new()
    {
        //Misc stuff from yesalerady
        {"misc1", "Use the teleporter?"},
        {"misc2", "Return to the levemete"},
//        {"misc2b", "Return to the starting point for the Praetorium?   ※You may be unable to re-enter ongoing battles."}, //haha this is bad
        {"misc3", "Duty calls"},
        {"misc4", "Are you interested"},    
        {"misc5", "Move immediately to sealed area"},
        
        // Teleport offers  
        {"teleport", "Accept Teleport to"},
   //     {"teleport2", "Teleport to the"},
        {"teleport3", "Would you like to teleport"},
        {"teleport4", "Accept Teleport"},
   //     {"return", "Return to the"},
        
        // Party invites (already handled by PartyService, but added as backup)
        {"party", "Would you like to join the party"},
        {"party2", "Join the party"}
    };
    
    private DateTime lastCheckTime = DateTime.MinValue;
    private readonly TimeSpan checkInterval = TimeSpan.FromMilliseconds(500); // Check every 500ms
    private DateTime lastTeleportCheckTime = DateTime.MinValue;
    private readonly TimeSpan teleportCheckInterval = TimeSpan.FromMilliseconds(100);
    private readonly TimeSpan teleportHandleCooldown = TimeSpan.FromMilliseconds(250);
    private string lastHandledDialog = "";
    private DateTime lastHandledTime = DateTime.MinValue;
    private readonly TimeSpan handleCooldown = TimeSpan.FromSeconds(2); // Don't spam same dialog
    private DateTime lastTeleportNotificationDiagnosticTime = DateTime.MinValue;
    private readonly TimeSpan teleportNotificationDiagnosticCooldown = TimeSpan.FromMilliseconds(250);
    private bool teleportRepairRetryRequested;
    
    public AutoYesService(Plugin plugin, ICondition condition, IPluginLog log)
        : this(plugin, condition, log, () => plugin.ConfigManager.GetActiveConfig(),
            () => GameHelpers.TryReadSelectYesnoPrompt(out var text) ? text : null,
            () => GameHelpers.ClickYesIfVisible(requireEnabled: true))
    {
    }

    internal AutoYesService(Plugin plugin, ICondition condition, IPluginLog log,
        Func<CharacterConfig?> getConfig, Func<string?> readPrompt, Func<bool> clickYes)
    {
        this.plugin = plugin;
        this.condition = condition;
        this.log = log;
        this.getConfig = getConfig;
        this.readPrompt = readPrompt;
        this.clickYes = clickYes;
    }
    
    public void Dispose()
    {
        // Nothing to dispose
    }
    
    /// <summary>
    /// Check for auto-yes dialogs and click Yes if enabled and pattern matches.
    /// This should be called regularly (e.g., in plugin update loop).
    /// </summary>
    public void Update()
    {
        RaiseOfferActive = false;
        var config = getConfig();
        if (config == null || !config.Enabled)
        {
            handledRaiseDialog = string.Empty;
            lastRaiseAcceptedTime = DateTime.MinValue;
            return;
        }

        var now = DateTime.Now;
        var prompt = readPrompt();
        if (SelectYesnoPromptClassifier.Classify(prompt ?? string.Empty, GameHelpers.NativePrompt) == SelectYesnoPromptKind.Raise)
        {
            RaiseOfferActive = true;
            if (plugin.RaidModeService is { IsEnabled: true, AcceptRez: false }) return;
            // Own the visible offer even when its button is not actionable yet.
            if (handledRaiseDialog != prompt && now - lastRaiseAcceptedTime >= handleCooldown
                && ClickYesAndLog(prompt!, "Raise offer"))
            {
                handledRaiseDialog = prompt!;
                lastRaiseAcceptedTime = now;
            }
            return;
        }
        handledRaiseDialog = string.Empty;
        // Give a successful Raise response time to close and begin revival before Return can run.
        RaiseOfferActive = now - lastRaiseAcceptedTime < handleCooldown;
        if (RaiseOfferActive)
            return;

        // Raid owns only resurrection acceptance; Return and generic recovery
        // dialogs remain manual even when ordinary profile auto-yes is enabled.
        if (plugin.RaidModeService?.IsEnabled == true) return;

        if (plugin.PhoenixDownRecoveryService.HoldMovement || plugin.PhoenixDownRecoveryService.DeferReturn)
            return;

        if (!GameHelpers.IsAddonVisible("_NotificationTelepo"))
            teleportRepairRetryRequested = false;

        if (plugin.AdsIntegrationService.ShouldPauseDutySystems)
            return;

        if (plugin.RespawnService.ShouldOwnCurrentUnconsciousReviveFlow(config))
            return;

        TryExpandMinimizedTeleportOffer(config, now);

        if (plugin.AutomationService.IsUtilityGateActive
            || plugin.AdsUtilityIpcService.ShouldSuppressGenericYesNo())
            return;

        // Don't interfere during cutscenes or in combat
        if (condition[ConditionFlag.OccupiedInCutSceneEvent] || 
            condition[ConditionFlag.WatchingCutscene] ||
            condition[ConditionFlag.InCombat])
            return;

        if (now - lastTeleportCheckTime >= teleportCheckInterval)
        {
            lastTeleportCheckTime = now;
            unsafe
            {
                if (TryHandleTeleportOfferFast(config, now))
                    return;
            }
        }

        // Rate limit generic dialog checks.
        if (now - lastCheckTime < checkInterval)
            return;
        lastCheckTime = now;

        unsafe
        {
            if (!GameHelpers.TryReadSelectYesnoPrompt(out var dialogText))
            {
                TryExpandMinimizedTeleportOffer(config, now);
                return;
            }
                
            // Check if we recently handled this same dialog
            if (dialogText == lastHandledDialog && now - lastHandledTime < handleCooldown)
                return;
                
            log.Debug($"[AutoYes] Dialog detected: {dialogText}");
            
            // Check for auto-yes patterns
            string? matchedKey = null;
            
            foreach (var kvp in autoYesPatterns)
            {
                if (dialogText.Contains(kvp.Value, StringComparison.OrdinalIgnoreCase))
                {
                    matchedKey = kvp.Key;
                    log.Debug($"[AutoYes] Pattern matched: {kvp.Key} -> {kvp.Value}");
                    break;
                }
            }
            
            if (matchedKey == null && string.Equals(dialogText.Trim(), GameHelpers.NativePrompt(102631), StringComparison.Ordinal))
                matchedKey = "misc5";

            if (!string.IsNullOrEmpty(matchedKey))
            {
                // Check if this is a party invite that should be handled by PartyService instead
                if (matchedKey.StartsWith("party") && config.PartyInviteAutoAccept)
                {
                    // Let PartyService handle party invites based on whitelist
                    log.Debug($"[AutoYes] Party invite detected, letting PartyService handle: {dialogText}");
                    return;
                }
                
                // Handle teleport offers
                if ((matchedKey.StartsWith("teleport") || matchedKey.StartsWith("return")) && config.TeleportOfferAutoAccept)
                {
                    log.Debug($"[AutoYes] Accepting teleport offer (config enabled)");
                    ClickYesAndLog(dialogText, "Teleport offer");
                    return;
                }
                else if (matchedKey.StartsWith("teleport") || matchedKey.StartsWith("return"))
                {
                    log.Debug($"[AutoYes] Skipping teleport offer (config disabled)");
                    return;
                }
                
                // Fallback: if no specific config, handle all non-party dialogs
                if (!matchedKey.StartsWith("party"))
                {
                    log.Debug($"[AutoYes] Accepting dialog (fallback)");
                    ClickYesAndLog(dialogText, autoYesPatterns[matchedKey]);
                    return;
                }
            }
        }
    }

    private unsafe bool TryHandleTeleportOfferFast(CharacterConfig config, DateTime now)
    {
        if (config == null || !config.Enabled || !config.TeleportOfferAutoAccept)
            return false;

        if (GameHelpers.TryReadSelectYesnoPrompt(out var dialogText))
        {
            if (!IsTeleportOfferText(dialogText))
                return false;

            if (dialogText == lastHandledDialog && now - lastHandledTime < teleportHandleCooldown)
                return true;

            log.Debug("[AutoYes] Fast teleport offer matched");
            ClickYesAndLog(dialogText, "Teleport offer");
            return true;
        }

        return TryExpandMinimizedTeleportOffer(config, now);
    }

    private bool IsTeleportOfferText(string dialogText)
        => SelectYesnoPromptClassifier.Classify(dialogText, GameHelpers.NativePrompt) == SelectYesnoPromptKind.Teleport;

    private bool TryExpandMinimizedTeleportOffer(CharacterConfig config, DateTime now)
    {
        if (config == null || !config.Enabled || !config.TeleportOfferAutoAccept)
            return false;

        if (GameHelpers.IsAddonVisible("SelectYesno"))
            return false;

        if (!GameHelpers.IsAddonVisible("_NotificationTelepo"))
            return false;

        if (GameHelpers.IsAddonVisible("Repair"))
        {
            if (!teleportRepairRetryRequested)
            {
                teleportRepairRetryRequested = true;
                plugin.AutomationService.RetryRepairAfterTeleportCollision(config);
            }

            return true;
        }

        if (teleportRepairRetryRequested && plugin.AdsUtilityIpcService.Current.IsRepairRunning)
            return true;

        if (now - lastTeleportNotificationDiagnosticTime < teleportNotificationDiagnosticCooldown)
            return true;

        lastTeleportNotificationDiagnosticTime = now;

        const string addonName = "_Notification";
        const bool updateState = true;
        const int callbackIndex = 0;
        const int callbackAction = 16;

        var callbackDispatched = GameHelpers.TryFireAddonCallback(
            addonName,
            updateState,
            out var callbackFailureReason,
            callbackIndex,
            callbackAction);

        var callbackFailure = string.IsNullOrEmpty(callbackFailureReason) ? "none" : callbackFailureReason;
        log.Debug($"[AutoYes] _NotificationTelepo detected; SelectYesno visible=false; callback addon=_Notification; updateState=true; args=[Int=0, Int=16]; callback dispatched={callbackDispatched.ToString().ToLowerInvariant()}; callbackFailureReason={callbackFailure}");
        return true;
    }
    
    private bool ClickYesAndLog(string dialogText, string dialogType)
    {
        try
        {
            if (plugin?.RaidModeService is { IsEnabled: true } raid
                && (!raid.AcceptRez || SelectYesnoPromptClassifier.Classify(dialogText, GameHelpers.NativePrompt) != SelectYesnoPromptKind.Raise))
                return false;
            // Use the existing GameHelpers method
            if (!clickYes())
                return false;
            
            // Track that we handled this dialog
            lastHandledDialog = dialogText;
            lastHandledTime = DateTime.Now;
            
            log.Information($"[AutoYes] Automatically clicked Yes on {dialogType}: {dialogText}");
            return true;
        }
        catch (Exception ex)
        {
            log.Error($"[AutoYes] Failed to click Yes on {dialogType}: {ex.Message}");
            return false;
        }
    }
}
