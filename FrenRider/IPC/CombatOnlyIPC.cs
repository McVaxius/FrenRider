using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FrenRider.Services;

namespace FrenRider.IPC;

/// <summary>
/// Active character combat settings for companion plugins.
/// </summary>
public sealed class CombatOnlyIPC : IDisposable
{
    public const string IsReadyEndpoint = "FrenRider.CombatOnly.IsReady";
    public const string ClearFrenNameEndpoint = "FrenRider.CombatOnly.ClearFrenName";
    public const string GmcAggroEndpoint = "FrenRider.GmcAggro.GetModes.v1";

    private readonly ConfigManager configManager;
    private readonly IPluginLog log;
    private readonly ICallGateProvider<bool> isReadyProvider;
    private readonly ICallGateProvider<bool> clearFrenNameProvider;
    private readonly ICallGateProvider<(int InDuty, int OutsideDuty)> gmcAggroProvider;

    public CombatOnlyIPC(IDalamudPluginInterface pluginInterface, ConfigManager configManager, IPluginLog log)
        : this(pluginInterface, configManager, log, static () => false)
    {
    }

    internal CombatOnlyIPC(IDalamudPluginInterface pluginInterface, ConfigManager configManager, IPluginLog log, Func<bool> characterAvailable)
    {
        this.configManager = configManager;
        this.log = log;

        isReadyProvider = pluginInterface.GetIpcProvider<bool>(IsReadyEndpoint);
        clearFrenNameProvider = pluginInterface.GetIpcProvider<bool>(ClearFrenNameEndpoint);
        gmcAggroProvider = pluginInterface.GetIpcProvider<(int InDuty, int OutsideDuty)>(GmcAggroEndpoint);

        isReadyProvider.RegisterFunc(() => true);
        clearFrenNameProvider.RegisterFunc(ClearActiveFrenName);
        gmcAggroProvider.RegisterFunc(() => characterAvailable() ? configManager.GetGmcAggroModes() : (-1, -1));
    }

    public void Dispose()
    {
        gmcAggroProvider.UnregisterFunc();
        clearFrenNameProvider.UnregisterFunc();
        isReadyProvider.UnregisterFunc();
    }

    private bool ClearActiveFrenName()
    {
        try
        {
            var cleared = configManager.ClearActiveFrenName();
            if (cleared)
                log.Information("[FrenRider][CombatOnly] Cleared and saved FrenName for the active character configuration.");
            else
                log.Warning("[FrenRider][CombatOnly] Could not clear FrenName because no active account configuration could be saved.");

            return cleared;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[FrenRider][CombatOnly] Failed to clear the active FrenName.");
            return false;
        }
    }
}
