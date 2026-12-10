using Dalamud.Interface.ManagedFontAtlas;
using AethertekUI.Dalamud;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Interface.Windowing;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using ECommons;
using FrenRider.IPC;
using FrenRider.Models;
using FrenRider.Services;
using FrenRider.Windows;
using AethertekUI;
using Dalamud.Interface.Utility;
using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace FrenRider;

public sealed partial class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IUnlockState UnlockState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IPartyList PartyList { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;

    internal Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap OriginalIcon
        => TextureProvider.GetFromFile(System.IO.Path.Combine(
            PluginInterface.AssemblyLocation.DirectoryName ?? "", "icon.png")).GetWrapOrEmpty();
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInteropProvider { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IDutyState DutyState { get; private set; } = null!;
    [PluginService] internal static IToastGui ToastGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/frenrider";
    private const string AliasCommandName = "/fr";

    public Configuration Configuration { get; init; }
    public ConfigManager ConfigManager { get; init; }
    public FrenTracker FrenTracker { get; init; }
    public ZoneService ZoneService { get; init; }
    public FrenTeleportService FrenTeleportService { get; init; }
    public AdsDutyIpcService AdsDutyIpcService { get; init; }
    public AdsIntegrationService AdsIntegrationService { get; init; }
    public AdsUtilityIpcService AdsUtilityIpcService { get; init; }
    public AdsReflectionIpcService AdsReflectionIpcService { get; init; }
    public BossModActionTweaksService BossModActionTweaksService { get; init; }
    public BossModConflictWarningService BossModConflictWarningService { get; init; }
    public DaedalusTargetModeService DaedalusTargetModeService { get; init; }
    public ExternalAutomationCleanupService ExternalAutomationCleanupService { get; init; }
    public CoppeliaPowerlevelLeaseService CoppeliaPowerlevelLeaseService { get; init; }
    public AdsHyperFocusLeaseService AdsHyperFocusLeaseService { get; init; }
    public FollowService FollowService { get; init; }
    public MountService MountService { get; init; }
    public CombatService CombatService { get; init; }
    internal BeastCaptureService BeastCaptureService { get; init; }
    public AutomationService AutomationService { get; init; }
    public FormationService FormationService { get; init; }
    public AutorotIpcService AutorotIpcService { get; init; }
    public QuestionableIpcService QuestionableIpcService { get; init; }
    public PartyService PartyService { get; init; }
    public VideoPlaybackService VideoPlaybackService { get; init; }
    public DutyInteractService DutyInteractService { get; init; }
    public ExitBehaviourService ExitBehaviourService { get; init; }
    public FateSyncService FateSyncService { get; init; }
    public YesAlreadyIPC YesAlreadyIPC { get; init; }
    public CombatOnlyIPC CombatOnlyIPC { get; init; }
    public DadIPC DadIPC { get; init; }
    public AutoYesService AutoYesService { get; init; }
    public RespawnService RespawnService { get; init; }
    public RaidModeService RaidModeService { get; init; }
    internal PhoenixDownRecoveryService PhoenixDownRecoveryService { get; init; }
    public AutoDutyDetectionService AutoDutyDetectionService { get; init; }
    public bool ECommonsAvailable { get; private set; }

    public readonly WindowSystem WindowSystem = new("FrenRider");
    private ConfigWindow ConfigWindow { get; init; }
    private MainWindow MainWindow { get; init; }
    private MagiaMiniWindow MagiaMiniWindow { get; init; }
    public RaidWindow RaidWindow { get; init; }
    private AutoDutyWarningWindow AutoDutyWarningWindow { get; init; }

    private IDtrBarEntry? dtrEntry;
    private bool wasLoggedIn;
    private bool loggingOutCleanupDone;
    private int loginDetectionDelay;
    private bool wasPluginEnabled = false;
    private bool wasEffectivelyEnabled;
    private bool dutyWaitSuspended;
    private bool startupCastingSettingsPending = true;
    private int companionSuiteCheckPending = 1;

    internal static bool IsAutomaticActivationAllowed(CharacterConfig? config)
        => config?.IsEnabledForDuty(IsBoundByDuty()) == true;

    internal static bool IsAutomaticCompanionCareAllowed(CharacterConfig? config)
        => !IsBoundByDuty() && config?.IsEnabledForDuty(false) == true;

    internal static bool IsBoundByDuty()
        => Condition is not null && (Condition[ConditionFlag.BoundByDuty]
            || Condition[ConditionFlag.BoundByDuty56] || Condition[ConditionFlag.BoundByDuty95]);

    internal bool IsFrenRiderEffectivelyEnabled => IsAutomaticActivationAllowed(ConfigManager.GetActiveConfig());

    internal string? AutomationProvider => AutorotIpcService.ReadAutomationProvider();
    internal bool IsFrenRiderRunActive => IsFrenRiderEffectivelyEnabled && AutomationProvider is not null;
    internal bool AreCombatRotationsEnabled => IsFrenRiderRunActive;

    internal bool IsWaitingForDuty => ConfigManager.GetActiveConfig() is { Enabled: true,
        ActivationMode: FrenRiderActivationMode.DutyOnly } && !IsFrenRiderEffectivelyEnabled;
    private readonly ChocoboExplorationService chocoboExploration;
    private int chocoboRequestGeneration;
    private readonly ChocoboSkillService chocoboSkills;
    private int chocoboSkillRequestGeneration;
    private readonly ChocoboFoodService chocoboFood;
    private int chocoboFoodRequestGeneration;
    private readonly ChocoboPurchaseService chocoboPurchase;
    private int chocoboPurchaseRequestGeneration;
    private DateTime nextFrameworkHitchLogUtc = DateTime.MinValue;
    private double lastSlowUpdateMs;
    private string lastSlowUpdateSource = "none";
    private FrenRiderFonts uiFonts = null!;
    private UiText uiText = null!;
    private AethertekUI.Dalamud.MaterialTextHost? shapedText;
    private MaterialTheme uiTheme = null!;
    private MaterialOptions<string> languageOptions = null!;
    private string appliedLanguage = "";
    private bool loadedBrand;
    private uint appliedAccent;
    private Vector3 accentDraft;
    private MaterialColorSettings colorDraft = new();
    private MaterialColorSettings? appliedSavedColors;
    private MaterialColorSettings? appliedColors;
    private MaterialColorSettings? paletteEditorDraft;
    private MaterialColorSettings? paletteEditorSaved;
    private int paletteEditorSelection = -1;
    private uint[]? lcarsEditorDraft;
    private (uint Background, uint First, uint Second, uint Third)? lcarsEditorSaved;
    private uint[]? glassWaveEditorDraft;
    private bool glassWaveEditorLights;
    private string glassImageEditorDraft = "";
    private string? glassImageEditorSaved;
    private readonly FileDialogManager glassImagePicker = new();
    private bool backgroundImagePickerOpen;
    private (uint First, uint Second, uint Third)? glassWaveEditorSaved;
    private (FrenRiderUiStyle Style, MaterialColorSettings? Glass, MaterialColorSettings? Spatial,
        MaterialColorSettings? Cyberpunk, uint Background, uint First, uint Second, uint Third) appliedSurface;
    private bool appliedSurfaceReady;
    private int checkedFontGeneration = -1;
    private int checkedHindiGeneration = -1;
    private bool fontIssueLogged;
    private readonly MaterialWindowFold fontStatusFold = new();
    private readonly MaterialWindowDecorations fontStatusDecorations = new();
    private readonly MaterialWindowOpacity fontStatusOpacity = new();
    private readonly Action<ImGuiWindowPtr> prepareFontStatusDecorations;
//	private readonly ICommandManager commandManager;

    public Plugin()
    {
        prepareFontStatusDecorations = fontStatusDecorations.Prepare;
        try
        {
            ECommonsMain.Init(PluginInterface, this);
            ECommonsAvailable = true;
            Log.Information("[FrenRider] ECommons initialized");
        }
        catch (Exception ex)
        {
            ECommonsAvailable = false;
            Log.Warning(ex, "[FrenRider] ECommons init failed; flying stuck escape disabled");
        }

        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Configuration.MigrateToCurrentVersion())
        {
            Configuration.Save();
            Log.Information($"[FrenRider] Migrated global configuration to v{Configuration.Version}");
        }

        ConfigManager = new ConfigManager(PluginInterface, Log);
        chocoboExploration = new ChocoboExplorationService(() => IsFrenRiderEffectivelyEnabled,
            () => IsAutomaticCompanionCareAllowed(ConfigManager.GetActiveConfig()));
        chocoboExploration.InitializeReload(Configuration.ChocoboProbeAfterReload,
            ClientState.IsLoggedIn ? PlayerState.ContentId : 0);

        FrenTracker = new FrenTracker(this);
        ZoneService = new ZoneService();
        FrenTeleportService = new FrenTeleportService(this, FrenTracker, ZoneService);
        AdsDutyIpcService = new AdsDutyIpcService(PluginInterface, Log);
        AdsIntegrationService = new AdsIntegrationService(this, AdsDutyIpcService);
        RaidModeService = new RaidModeService(this);
        RaidModeService.Initialize();
        AdsUtilityIpcService = new AdsUtilityIpcService(PluginInterface, Log);
        AdsReflectionIpcService = new AdsReflectionIpcService(this, PluginInterface, Log);
        AutorotIpcService = new AutorotIpcService(PluginInterface, Log);
        DaedalusTargetModeService = new DaedalusTargetModeService(PluginInterface, TargetManager, ToastGui, Log);
        BossModConflictWarningService = new BossModConflictWarningService(PluginInterface, ToastGui, Log);
        BossModActionTweaksService = new BossModActionTweaksService(this);
        var externalAutomationCommandSender = new DalamudExternalAutomationCommandSender();
        var daedalusAutomationController = new AutorotDaedalusAutomationController(AutorotIpcService);
        ExternalAutomationCleanupService = new ExternalAutomationCleanupService(
            externalAutomationCommandSender,
            new BossModExternalAutomationSnapshotProvider(PluginInterface, Log),
            message => Log.Information(message),
            message => Log.Warning(message),
            new AutorotRsrCleanupController(AutorotIpcService, externalAutomationCommandSender),
            daedalusAutomationController,
            AutorotIpcService);
        CoppeliaPowerlevelLeaseService = new CoppeliaPowerlevelLeaseService(this);
        FollowService = new FollowService(this, FrenTracker, ZoneService);
        MountService = new MountService(this, FrenTracker, ZoneService);
        QuestionableIpcService = new QuestionableIpcService(PluginInterface, Log);
        CombatService = new CombatService(this, FrenTracker, ZoneService, QuestionableIpcService);
        BeastCaptureService = new BeastCaptureService(this);
        AdsHyperFocusLeaseService = new AdsHyperFocusLeaseService(this);
        AutomationService = new AutomationService(this, FrenTracker, ZoneService);
        CompanionSnapshot? ownedSkillBefore = null;
        ChocoboSkillStep? ownedSkillStep = null;
        chocoboSkills = new ChocoboSkillService(CanAllocateChocoboSkills,
            () => PlayerState.ContentId,
            () => ConfigManager.TryGetActiveConfig(out var active) ? active : null,
            () => GameHelpers.TryReadCompanion(out var info) ? info : null,
            (before, step) =>
            {
                var dispatched = GameHelpers.TryLearnCompanionSkill(before, step);
                if (dispatched) { ownedSkillBefore = before; ownedSkillStep = step; }
                return dispatched;
            },
            message => Log.Information($"[FrenRider][ChocoboSkills] {message}"),
            () => Environment.TickCount64,
            prepare: () =>
            {
                ownedSkillBefore = null;
                ownedSkillStep = null;
                return chocoboExploration.PrepareSkills(chocoboSkills.IsAutomatic);
            },
            prepared: () => chocoboExploration.SkillsReady,
            release: () =>
            {
                try
                {
                    if (ownedSkillBefore.HasValue && ownedSkillStep.HasValue
                        && chocoboExploration.OwnsReadySkillsWindow && CanAllocateChocoboSkills())
                        GameHelpers.RespondCompanionSkillConfirmation(ownedSkillBefore.Value, ownedSkillStep.Value, accept: false);
                }
                finally
                {
                    ownedSkillBefore = null;
                    ownedSkillStep = null;
                    chocoboExploration.Stop("skill allocation released its Skills window");
                }
            },
            confirm: (before, step) => GameHelpers.RespondCompanionSkillConfirmation(before, step));
        chocoboFood = new ChocoboFoodService(CanFeedChocobo,
            () => PlayerState.ContentId,
            () => ConfigManager.TryGetActiveConfig(out var active) ? active : null,
            item => GameHelpers.TryReadCompanionFood(item, out var state) ? state : null,
            GameHelpers.TryFeedCompanion,
            message => Log.Information($"[FrenRider][ChocoboFood] {message}"),
            () => Environment.TickCount64);
        chocoboPurchase = new ChocoboPurchaseService(CanPurchaseChocobo,
            () => PlayerState.ContentId,
            () => ConfigManager.TryGetActiveConfig(out var active) ? active : null,
            GameHelpers.GetCompanionSupplyStock, GameHelpers.GetInventoryGil,
            request =>
            {
                // Capability inspection is input-free. Missing/older ADS rejects before any local hold cleanup.
                try
                {
                    if (!ChocoboPurchaseService.SupportsTravelPolicy(PluginInterface
                        .GetIpcSubscriber<string>("ADS.GetCapabilitiesJson").InvokeFunc())) return false;
                }
                catch { return false; }
                FollowService.SuspendForTravel();
                MountService.PreemptFarChase("ADS companion purchase");
                return PluginInterface.GetIpcSubscriber<string, bool>("ADS.StartCurrencyShopPurchase")
                    .InvokeFunc(request.ToJson());
            },
            () => CompanionAdsPurchaseStatus.Parse(PluginInterface.GetIpcSubscriber<string>("ADS.GetShopPurchaseStatusJson").InvokeFunc()),
            operationId => PluginInterface.GetIpcSubscriber<string, bool>("ADS.CancelShopPurchase").InvokeFunc(operationId),
            message => Log.Information($"[FrenRider][ChocoboPurchase] {message}"),
            () => Environment.TickCount64);
        FormationService = new FormationService(this, FrenTracker);
        PartyService = new PartyService(this, Log, GameGui);
        PartyService.Initialize();
        VideoPlaybackService = new VideoPlaybackService(Configuration, Log, ChatGui);
        DutyInteractService = new DutyInteractService(this, FrenTracker, ZoneService);
        ExitBehaviourService = new ExitBehaviourService(this, FrenTracker, ZoneService);
        FateSyncService = new FateSyncService(this, ZoneService);
        YesAlreadyIPC = new YesAlreadyIPC(Log);
        CombatOnlyIPC = new CombatOnlyIPC(PluginInterface, ConfigManager, Log);
        AutoYesService = new AutoYesService(this, Condition, Log);
        RespawnService = new RespawnService(this);
        PhoenixDownRecoveryService = new PhoenixDownRecoveryService(new NativePhoenixRecoveryRuntime(this));
		
        // Initialize AutoDuty warning system
        AutoDutyWarningWindow = new AutoDutyWarningWindow(this, ChatGui, Log);
        AutoDutyDetectionService = new AutoDutyDetectionService(this, ChatGui, Framework, Log, AutoDutyWarningWindow);

        // Hook into FrenRider enabled state changes
        ConfigManager.OnEffectiveProfileChanging += EndCombatSettingsSession;
        ConfigManager.OnEffectiveProfileChanging += RaidModeService.Disable;
        ConfigManager.OnEffectiveProfileChanging += CancelChocoboSkillSession;
        ConfigManager.OnEffectiveProfileChanging += CancelChocoboFoodSession;
        ConfigManager.OnEffectiveProfileChanging += CancelChocoboPurchaseSession;
        ConfigManager.OnFrenRiderEnabledChanged += OnFrenRiderEnabledChanged;
        DadIPC = new DadIPC(PluginInterface, ConfigManager, FrenTracker, CombatService, Log);

        // Check for AutoDuty on plugin load if FrenRider is already enabled
        if (ConfigManager.GetActiveConfig().Enabled)
        {
            Log.Information("[FrenRider] Plugin loaded with FrenRider already enabled - checking for AutoDuty");
            OnFrenRiderEnabledChanged(true);
			//instead we stil just kill it outright.
			//commandManager?.ProcessCommand("/xldisableplugin AutoDuty");
        }

        ConfigWindow = new ConfigWindow(this);
        MainWindow = new MainWindow(this);
        MagiaMiniWindow = new MagiaMiniWindow(this);
        RaidWindow = new RaidWindow(this);

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(MagiaMiniWindow);
        WindowSystem.AddWindow(RaidWindow);
        WindowSystem.AddWindow(AutoDutyWarningWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the Fren Rider main window."
        });

        CommandManager.AddHandler(AliasCommandName, new CommandInfo(OnAliasCommand)
        {
            HelpMessage = "Fren Rider: /fr [on|off|stop|settings|s|mini|m|debug|testchocobo]; stop disables FrenRider until explicitly enabled; testchocobo opens reload-test controls; testchocobo on/off selects reload testing; testchocobo run/stop runs or stops discovery."
        });

        RefreshUiText();
        PluginInterface.UiBuilder.Draw += DrawUi;
        PluginInterface.UiBuilder.ResizeBuffers += ReleaseBackgroundGlassResources;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;

        // DTR bar
        SetupDtrBar();

        // Login detection (deferred via framework update to avoid thread issues)
        ClientState.Login += OnLoginEvent;
        ToastGui.ErrorToast += BossModActionTweaksService.OnErrorToast;
        PluginInterface.ActivePluginsChanged += OnCompanionSuiteDependenciesChanged;
        Framework.Update += OnFrameworkUpdate;
        DutyState.DutyCompleted += OnDutyCompleted;

        // If already logged in at plugin load, defer detection to framework update
        if (ClientState.IsLoggedIn)
        {
            wasLoggedIn = true;
            loginDetectionDelay = 3;
        }

        var loadedVersion = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "unknown";
        Log.Information($"[FrenRider] Loaded version {loadedVersion} from {PluginInterface.AssemblyLocation.FullName}");
        Log.Information("===Fren Rider loaded!===");
        Log.Information("[FrenRider][UI] build=devhub-FR-window-cleanup-20261010-01; guaranteed child/table cleanup after draw failures; Main/Mini style restoration after title errors");
        Log.Information($"[FrenRider][ChocoboProbe] available build={ChocoboExplorationService.BuildMarker}; command=/fr testchocobo");
        Log.Information("[FrenRider][ChocoboPurchase] available build=I496-food-03; manual=true; main-mini-stock-controls=true; gil-cap-setting=false; travel-checkbox=false");
    }

    public void Dispose()
    {
        RaidModeService.Dispose();
        System.Threading.Interlocked.Increment(ref chocoboRequestGeneration);
        chocoboExploration.Dispose();
        CancelChocoboSkillSession();
        CancelChocoboFoodSession();
        CancelChocoboPurchaseSession();
        EndCombatSettingsSession();
        ConfigManager.OnEffectiveProfileChanging -= EndCombatSettingsSession;
        ConfigManager.OnEffectiveProfileChanging -= RaidModeService.Disable;
        ConfigManager.OnEffectiveProfileChanging -= CancelChocoboSkillSession;
        ConfigManager.OnEffectiveProfileChanging -= CancelChocoboFoodSession;
        ConfigManager.OnEffectiveProfileChanging -= CancelChocoboPurchaseSession;
        PhoenixDownRecoveryService.Dispose();
        ToastGui.ErrorToast -= BossModActionTweaksService.OnErrorToast;
        BossModActionTweaksService.ResetRecovery();
        FollowService.Dispose();
        MountService.ResetFateClingHold();

        Framework.Update -= OnFrameworkUpdate;
        PluginInterface.ActivePluginsChanged -= OnCompanionSuiteDependenciesChanged;
        DutyState.DutyCompleted -= OnDutyCompleted;
        ClientState.Login -= OnLoginEvent;

        PluginInterface.UiBuilder.Draw -= DrawUi;
        PluginInterface.UiBuilder.ResizeBuffers -= ReleaseBackgroundGlassResources;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        glassImagePicker.Reset();
        ReleaseWindowResources();
        WindowSystem.RemoveAllWindows();

        ConfigWindow.Dispose();
        MainWindow.Dispose();
        MagiaMiniWindow.Dispose();
        uiText.Dispose();

        AutorotIpcService.Dispose();
        QuestionableIpcService.Dispose();
        CoppeliaPowerlevelLeaseService.Dispose();
        AdsHyperFocusLeaseService.Dispose();
        AdsDutyIpcService.Dispose();
        AdsUtilityIpcService.Dispose();
        AutomationService.Dispose();
        AdsReflectionIpcService.Dispose();
        PartyService.Dispose();
        VideoPlaybackService.Dispose();
        ExitBehaviourService.Dispose();
        YesAlreadyIPC.Dispose();
        CombatOnlyIPC.Dispose();
        DadIPC.Dispose();
        AutoYesService.Dispose();
        AutoDutyDetectionService.Dispose();

        dtrEntry?.Remove();

        CommandManager.RemoveHandler(AliasCommandName);
        CommandManager.RemoveHandler(CommandName);

        if (ECommonsAvailable)
        {
            try
            {
                ECommonsMain.Dispose();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[FrenRider] ECommons dispose failed");
            }

            ECommonsAvailable = false;
        }
    }

    private readonly System.Collections.Generic.Dictionary<Dalamud.Interface.Windowing.Window, AethertekUI.Dalamud.MaterialAppearanceTitleBar> appearanceTitleBars = new();
    private MaterialGlassRenderer? backgroundGlass;
    private bool backgroundWasBlurred;

    private void PrepareAppearanceTitleBars()
    {
        foreach (var owner in WindowSystem.Windows.OfType<Dalamud.Interface.Windowing.Window>())
        {
            if ((owner.Flags & ImGuiWindowFlags.NoTitleBar) != 0 || appearanceTitleBars.ContainsKey(owner)) continue;
            var actions = AethertekUI.Dalamud.MaterialAppearanceTitleBar.Register(owner,
                () => new(UiText.T("Language"), UiText.T("Compact mode"), UiText.T("Transparency"), UiText.T("Color")),
                DrawLanguageSelector,
                () => { Configuration.UiCompact = !Configuration.UiCompact; Configuration.Save(); },
                DrawWindowAppearance, DrawTitleColour,
                () => SetKrangle(!Configuration.KrangleEnabled),
                () => UiText.T("Krangle") + ": " + UiText.T(Configuration.KrangleEnabled ? "On" : "Off"),
                () => owner is MainWindow
                    ? new(Configuration.UiLanguageVisibleOnMainWindow, Configuration.UiCompactVisibleOnMainWindow, Configuration.UiTransparencyVisibleOnMainWindow, true)
                    : new(true, true, true, true));
            actions.RegisterWindowControls(
                () => { Configuration.UiStylingEnabled = !Configuration.UiStylingEnabled; Configuration.Save(); },
                () => UiText.T(Configuration.UiStylingEnabled ? "Use native UI" : "Use styled UI"),
                () => { Configuration.UiWindowsLocked = !Configuration.UiWindowsLocked; Configuration.Save(); },
                () => UiText.T(Configuration.UiWindowsLocked ? "Unlock windows" : "Lock windows"));
            appearanceTitleBars.Add(owner, actions);
        }
    }

    internal void DrawAppearanceTitleBarPopups(Dalamud.Interface.Windowing.Window owner, MaterialWindowOpacity opacity)
    {
        var native = Dalamud.Bindings.ImGui.ImGuiP.FindWindowByName(owner.WindowName);
        if (backgroundGlass != null)
            backgroundGlass.Opacity = Configuration.UiTransparencyEnabled
                ? native.IsNull || native.Appearing ? Configuration.UiWindowOpacityPercent / 100f : opacity.CurrentOpacity : 1;
        if (appearanceTitleBars.TryGetValue(owner, out var actions)) actions.DrawPopups();
    }

    internal MaterialTitlebarStatus? TitlebarStatus()
    {
        if (!Configuration.UiShowTitlebarStatus) return null;
        var active = ConfigManager.GetActiveConfig();
        var state = UiText.T(!ClientState.IsLoggedIn ? "Not logged in" : !active.Enabled ? "Disabled" : FollowService.State.ToString());
        var provider = CombatService.GetConfiguredRotationProvider(active);
        var inDuty = Condition[ConditionFlag.BoundByDuty] || Condition[ConditionFlag.BoundByDuty56] || Condition[ConditionFlag.BoundByDuty95];
        var dutyOwner = !inDuty ? UiText.T("None")
            : AdsIntegrationService.IsControllingDuty ? "ADS"
            : CombatService.DutyAuthority == DutyCombatAuthority.QuestionableSolo ? "Questionable"
            : AdsIntegrationService.IsHandoffPending ? UiText.T("Titlebar.Unavailable")
            : active.Enabled && CombatService.DutyAuthority == DutyCombatAuthority.FrenRider ? "FrenRider" : UiText.T("Titlebar.Unavailable");
        var rotation = UiText.T("Configured rotation provider") + ": " + provider;
        var ownership = UiText.T("Duty owner") + ": " + dutyOwner;
        var followDetail = ClientState.IsLoggedIn && active.Enabled ? UiText.T(FollowService.StateDetail) : string.Empty;
        var concise = string.Join(" | ", new[] { state, rotation, ownership });
        var detailed = string.Join(" | ", new[] { concise, followDetail }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var tooltip = string.Join("\n", state, followDetail, rotation, ownership,
            UiText.T(CombatService.State.ToString()), UiText.T(CombatService.StateDetail), UiText.T(AdsIntegrationService.StatusText));
        return new(Configuration.UiDetailedTitlebarStatus ? detailed : concise, state, tooltip);
    }

    private void DrawTitleColour()
    {
        using var controls = MaterialControls.Push(FrenRiderPresentation.Controls(Configuration.UiCompact ? 28 : 32, 18));
        var changed = DrawColourEditor("titlebar-colour");
        ImGui.Separator();
        changed |= DrawBackgroundBlurControls("titlebar-blur");
        if (changed) Configuration.Save();
    }

    private bool DrawBackgroundBlurControls(string id)
    {
        var changed = false;
        var settings = Configuration.UiColors ?? new MaterialColorSettings();
        var mode = FrenRiderPresentation.ColorMode(Configuration);
        var enabled = settings.HasBackgroundBlur(mode);
        ImGui.PushID(id);
        try
        {
            using (UiGui.SettingRow("Background blur"))
                if (UiGui.Checkbox("Background blur###UiBackgroundBlur", ref enabled))
                { Configuration.UiColors = colorDraft = settings = settings.WithBackgroundBlur(mode, enabled); changed = true; }
            ImGui.BeginDisabled(!enabled);
            try
            {
                var percent = settings.BackgroundBlurPercent;
                using (UiGui.SettingRow("Blur (%)"))
                {
                    ImGui.SetNextItemWidth(180 * MaterialTheme.Metrics.Scale);
                    if (UiGui.AppearanceSliderInt("Blur (%)###UiBackgroundBlurPercent", ref percent, 0, 100, "%d%%", ImGuiSliderFlags.AlwaysClamp))
                    { Configuration.UiColors = colorDraft = settings with { BackgroundBlurPercent = percent }; changed = true; }
                }
            }
            finally { ImGui.EndDisabled(); }
            var glass = backgroundGlass;
            if (Configuration.UiStyle == FrenRiderUiStyle.Glassmorphism &&
                Configuration.UiGlassBackground == FrenRiderGlassBackground.Image)
            {
                UiGui.TextUnformatted("Image backgrounds remain visible to screenshots.");
                return changed;
            }
            var paused = glass?.ScreenshotsPaused == true;
            ImGui.BeginDisabled(!paused && glass?.CanPauseForScreenshots != true);
            try
            {
                using (UiGui.SettingRow("Pause backdrop for screenshots"))
                    if (UiGui.Checkbox("Pause backdrop for screenshots###UiBackgroundScreenshotPause", ref paused))
                        glass?.TrySetScreenshotsPaused(paused);
            }
            finally { ImGui.EndDisabled(); }
        }
        finally { ImGui.PopID(); }
        return changed;
    }

    private bool DrawColourEditor(string id)
    {
        var changed = false;
        ImGui.PushID(id);
        try
        {
            var contrast = Configuration.UiHighlightContrastPercent;
            using (UiGui.SettingRow("Highlight contrast"))
            {
                if (UiGui.AppearanceSliderInt("##UiHighlightContrastPercent", ref contrast, 0, 100, "%d%%", ImGuiSliderFlags.AlwaysClamp))
                    Configuration.UiHighlightContrastPercent = contrast;
                changed |= ImGui.IsItemDeactivatedAfterEdit();
            }
            UiHelpers.SafeWrappedText("Makes controls and selection states more distinct.");
            ImGui.Spacing();
        }
        finally { ImGui.PopID(); }
        var selection = Configuration.UiStyle switch
        {
            FrenRiderUiStyle.Glassmorphism => 3, FrenRiderUiStyle.Spatial => 4, FrenRiderUiStyle.Cyberpunk => 5,
            _ => (int)colorDraft.Mode is >= 0 and <= 2 ? (int)colorDraft.Mode : 0,
        };
        string[] choices = ["Auto", "Picker", "LCARS", "Glassmorphism", "Spatial", "Cyberpunk"];
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        for (var index = 0; index < choices.Length; index++)
        {
            if (index % 3 != 0)
            {
                var width = MaterialText.Measure(UiText.T(choices[index])).X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X;
                if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width <= right) ImGui.SameLine();
            }
            if (!UiGui.RadioButton(choices[index], selection == index)) continue;
            if (selection == index) continue;
            selection = index;
            Configuration.UiStyle = index switch
            {
                3 => FrenRiderUiStyle.Glassmorphism, 4 => FrenRiderUiStyle.Spatial,
                5 => FrenRiderUiStyle.Cyberpunk, _ => FrenRiderUiStyle.Classic,
            };
            if (index < 3) Configuration.UiColors = colorDraft = colorDraft with { Mode = (MaterialColorMode)index };
            paletteEditorSelection = -1;
            changed = true;
        }
        ImGui.Spacing();
        if (selection == 0)
        {
            if (MaterialAppearanceSelector.DrawPalette(id, ref accentDraft,
                    new(UiText.T("Color"), UiText.T("Language"), UiText.T("Teal"), UiText.T("Blue"), UiText.T("Pink"), UiText.T("Custom RGB"))))
            { Configuration.UiAccentRgb = MaterialColorSettings.ToRgb(accentDraft); changed = true; }
            ImGui.PushID(id);
            try
            {
                if (DrawPaletteReset(MaterialColorSettings.ToRgb(accentDraft) == FrenRiderPresentation.ReferenceAccent))
                {
                    accentDraft = MaterialColorSettings.Rgb(FrenRiderPresentation.ReferenceAccent);
                    if (Configuration.UiAccentRgb != FrenRiderPresentation.ReferenceAccent)
                    { Configuration.UiAccentRgb = FrenRiderPresentation.ReferenceAccent; changed = true; }
                }
            }
            finally { ImGui.PopID(); }
            return changed;
        }
        ImGui.PushID(id);
        try
        {
            if (selection == 2)
            {
                var saved = (Configuration.UiLcarsBackgroundRgb, Configuration.UiLcarsBar1Rgb,
                    Configuration.UiLcarsBar2Rgb, Configuration.UiLcarsBar3Rgb);
                if (lcarsEditorDraft is null || lcarsEditorSaved != saved)
                {
                    lcarsEditorDraft = [saved.Item1, saved.Item2, saved.Item3, saved.Item4];
                    lcarsEditorSaved = saved;
                }
                string[] labels = ["Background", "Bar colour 1", "Bar colour 2", "Bar colour 3"];
                uint[] defaults = [FrenRider.Configuration.DefaultLcarsBackgroundRgb, FrenRider.Configuration.DefaultLcarsBar1Rgb,
                    FrenRider.Configuration.DefaultLcarsBar2Rgb, FrenRider.Configuration.DefaultLcarsBar3Rgb];
                var completed = false;
                var labelWidth = labels.Max(label => MaterialText.Measure(UiText.T(label)).X);
                for (var index = 0; index < labels.Length; index++)
                    completed |= DrawRgbEditor(labels[index], ref lcarsEditorDraft[index], labelWidth, defaults[index]);
                if (DrawPaletteReset(lcarsEditorDraft.SequenceEqual(defaults)))
                { defaults.CopyTo(lcarsEditorDraft, 0); completed = true; }
                var draft = (lcarsEditorDraft[0], lcarsEditorDraft[1], lcarsEditorDraft[2], lcarsEditorDraft[3]);
                if (completed && draft != saved)
                {
                    Configuration.UiLcarsBackgroundRgb = draft.Item1;
                    Configuration.UiLcarsBar1Rgb = draft.Item2;
                    Configuration.UiLcarsBar2Rgb = draft.Item3;
                    Configuration.UiLcarsBar3Rgb = draft.Item4;
                    lcarsEditorSaved = draft;
                    changed = true;
                }
            }
            else
            {
                var saved = FrenRiderPresentation.Palette(Configuration);
                if (paletteEditorDraft is null || paletteEditorSelection != selection || paletteEditorSaved != saved)
                {
                    paletteEditorDraft = saved;
                    paletteEditorSaved = saved;
                    paletteEditorSelection = selection;
                }
                var background = paletteEditorDraft.BackgroundRgb;
                var controls = paletteEditorDraft.ControlsRgb;
                var text = paletteEditorDraft.TextRgb;
                var defaults = FrenRider.Configuration.DefaultPalette(Configuration.UiStyle);
                var labelWidth = new[] { "Background", "Controls", "Text" }.Max(label => MaterialText.Measure(UiText.T(label)).X);
                var completed = DrawRgbEditor("Background", ref background, labelWidth, defaults.BackgroundRgb);
                completed |= DrawRgbEditor("Controls", ref controls, labelWidth, defaults.ControlsRgb);
                completed |= DrawRgbEditor("Text", ref text, labelWidth, defaults.TextRgb);
                if (DrawPaletteReset(background == defaults.BackgroundRgb && controls == defaults.ControlsRgb && text == defaults.TextRgb))
                {
                    background = defaults.BackgroundRgb;
                    controls = defaults.ControlsRgb;
                    text = defaults.TextRgb;
                    completed = true;
                }
                paletteEditorDraft = paletteEditorDraft with { BackgroundRgb = background, ControlsRgb = controls, TextRgb = text };
                if (completed && paletteEditorDraft != saved)
                {
                    if (selection == 1) Configuration.UiColors = colorDraft = paletteEditorDraft;
                    else if (selection == 3) Configuration.UiGlassColors = paletteEditorDraft;
                    else if (selection == 4) Configuration.UiSpatialColors = paletteEditorDraft;
                    else Configuration.UiCyberpunkColors = paletteEditorDraft;
                    paletteEditorSaved = paletteEditorDraft;
                    changed = true;
                }
                if (selection == 3)
                {
                    changed |= DrawGlassBackgroundSelector();
                    if (Configuration.UiGlassBackground == FrenRiderGlassBackground.Image) return changed;
                    var animate = Configuration.UiGlassAnimation;
                    if (UiGui.Checkbox("Animation", ref animate)) { Configuration.UiGlassAnimation = animate; changed = true; }
                    ImGui.BeginDisabled(!animate);
                    try
                    {
                        var speed = Configuration.UiGlassAnimationSpeed;
                        var gap = ImGui.GetStyle().ItemSpacing.X;
                        var minimum = Math.Max(110 * MaterialTheme.Metrics.Scale,
                            MaterialText.Measure("10.00").X + ImGui.GetStyle().FramePadding.X * 2);
                        var resetWidth = MaterialText.Measure(UiText.T("Reset")).X + ImGui.GetStyle().FramePadding.X * 2;
                        UiGui.TextUnformatted("Movement speed (x)");
                        var inlineReset = ImGui.GetContentRegionAvail().X >= minimum + gap + resetWidth;
                        var available = ImGui.GetContentRegionAvail().X - (inlineReset ? gap + resetWidth : 0);
                        ImGui.SetNextItemWidth(Math.Max(minimum, Math.Min(150 * MaterialTheme.Metrics.Scale, available)));
                        var speedChanged = UiGui.InputFloat("##GlassAnimationSpeed", ref speed, format: "%.2f");
                        speed = FrenRider.Configuration.NormalizeGlassAnimationSpeed(speed);
                        if (inlineReset) ImGui.SameLine();
                        ImGui.BeginDisabled(speed == 1f);
                        try
                        {
                            if (UiGui.SmallButton("Reset##reset-GlassAnimationSpeed"))
                            { speed = 1f; speedChanged = true; }
                        }
                        finally { ImGui.EndDisabled(); }
                        if (speedChanged && speed != Configuration.UiGlassAnimationSpeed)
                        { Configuration.UiGlassAnimationSpeed = speed; changed = true; }
                    }
                    finally { ImGui.EndDisabled(); }
                    ImGui.Spacing();
                    var lights = Configuration.UiGlassBackground == FrenRiderGlassBackground.Lights;
                    UiGui.TextUnformatted(lights ? "Light colours" : "Wave colours");
                    var waveSaved = lights
                        ? (Configuration.UiGlassLight1Rgb, Configuration.UiGlassLight2Rgb, Configuration.UiGlassLight3Rgb)
                        : (Configuration.UiGlassWave1Rgb, Configuration.UiGlassWave2Rgb, Configuration.UiGlassWave3Rgb);
                    if (glassWaveEditorDraft is null || glassWaveEditorSaved != waveSaved || glassWaveEditorLights != lights)
                    {
                        glassWaveEditorDraft = [waveSaved.Item1, waveSaved.Item2, waveSaved.Item3];
                        glassWaveEditorSaved = waveSaved;
                        glassWaveEditorLights = lights;
                    }
                    string[] waveLabels = lights ? ["Light colour 1", "Light colour 2", "Light colour 3"]
                        : ["Wave colour 1", "Wave colour 2", "Wave colour 3"];
                    uint[] waveDefaults = [FrenRider.Configuration.DefaultGlassWave1Rgb,
                        FrenRider.Configuration.DefaultGlassWave2Rgb, FrenRider.Configuration.DefaultGlassWave3Rgb];
                    var waveLabelWidth = waveLabels.Max(label => MaterialText.Measure(UiText.T(label)).X);
                    var waveCompleted = false;
                    for (var index = 0; index < waveLabels.Length; index++)
                        waveCompleted |= DrawRgbEditor(waveLabels[index], ref glassWaveEditorDraft[index], waveLabelWidth, waveDefaults[index]);
                    ImGui.BeginDisabled(glassWaveEditorDraft.SequenceEqual(waveDefaults));
                    try
                    {
                        if (UiGui.Button(lights ? "Reset light colours##reset-wave-colours" : "Reset wave colours##reset-wave-colours"))
                        { waveDefaults.CopyTo(glassWaveEditorDraft, 0); waveCompleted = true; }
                    }
                    finally { ImGui.EndDisabled(); }
                    var waveDraft = (glassWaveEditorDraft[0], glassWaveEditorDraft[1], glassWaveEditorDraft[2]);
                    if (waveCompleted && waveDraft != waveSaved)
                    {
                        if (lights)
                        {
                            Configuration.UiGlassLight1Rgb = waveDraft.Item1;
                            Configuration.UiGlassLight2Rgb = waveDraft.Item2;
                            Configuration.UiGlassLight3Rgb = waveDraft.Item3;
                        }
                        else
                        {
                            Configuration.UiGlassWave1Rgb = waveDraft.Item1;
                            Configuration.UiGlassWave2Rgb = waveDraft.Item2;
                            Configuration.UiGlassWave3Rgb = waveDraft.Item3;
                        }
                        glassWaveEditorSaved = waveDraft;
                        changed = true;
                    }
                }
            }
            return changed;
        }
        finally { ImGui.PopID(); }
    }

    private bool DrawGlassBackgroundSelector()
    {
        var changed = false;
        var mode = (int)Configuration.UiGlassBackground;
        using (UiGui.SettingRow("Background mode"))
        {
            ImGui.SetNextItemWidth(200 * MaterialTheme.Metrics.Scale);
            if (UiGui.Combo("Background mode", ref mode, ["Waves", "Lights", "Image"], 3))
            { Configuration.UiGlassBackground = (FrenRiderGlassBackground)mode; changed = true; }
        }
        if (Configuration.UiGlassBackground == FrenRiderGlassBackground.Lights)
        {
            var effect = (int)Configuration.UiGlassLights;
            using (UiGui.SettingRow("Light effect"))
            {
                ImGui.SetNextItemWidth(240 * MaterialTheme.Metrics.Scale);
                if (UiGui.Combo("Light effect", ref effect, ["Ambient glows", "Sweeping beams", "Mouse-following glow"], 3))
                { Configuration.UiGlassLights = (FrenRiderGlassLights)effect; changed = true; }
            }
        }
        if (Configuration.UiGlassBackground == FrenRiderGlassBackground.Image)
        {
            var saved = Configuration.UiGlassImagePath ?? "";
            if (glassImageEditorSaved != saved)
            { glassImageEditorDraft = saved; glassImageEditorSaved = saved; }
            using (UiGui.SettingRow("Image file"))
            {
                ImGui.SetNextItemWidth(Math.Max(160 * MaterialTheme.Metrics.Scale, ImGui.GetContentRegionAvail().X));
                UiGui.InputText("Image file", ref glassImageEditorDraft, 4096);
            }
            var inlineButtons = ImGui.GetContentRegionAvail().X >=
                MaterialText.Measure(UiText.T("Browse...")).X + MaterialText.Measure(UiText.T("Load image")).X +
                ImGui.GetStyle().FramePadding.X * 4 + ImGui.GetStyle().ItemSpacing.X;
            if (UiGui.Button("Browse..."))
            {
                    glassImagePicker.OpenFileDialog(UiText.T("Choose background image") + "###FrenRiderBackgroundImagePicker",
                        UiText.T("Images") + "{.png,.jpg,.jpeg,.bmp,.gif,.webp,.tif,.tiff,.dds,.tga},.*",
                        (accepted, path) =>
                        {
                            backgroundImagePickerOpen = false;
                            if (!accepted) return;
                            var previous = Configuration.UiGlassImagePath;
                            Configuration.UiGlassImagePath = glassImageEditorDraft = glassImageEditorSaved = path;
                            if (path != previous) Configuration.Save();
                        });
                backgroundImagePickerOpen = true;
            }
            if (inlineButtons) ImGui.SameLine();
            if (UiGui.Button("Load image"))
            {
                var path = glassImageEditorDraft.Trim().Trim('"');
                Configuration.UiGlassImagePath = glassImageEditorDraft = glassImageEditorSaved = path;
                changed |= path != saved;
            }
            UiGui.TextWrapped("The image fills the window. Blur (%) applies to the image.");
            if (backgroundGlass?.ImageProblem is { } problem) UiGui.TextWrapped(problem);
        }
        return changed;
    }

    private static bool DrawPaletteReset(bool atDefault)
    {
        ImGui.BeginDisabled(atDefault);
        try { return UiGui.Button("Reset colours##reset-colours"); }
        finally { ImGui.EndDisabled(); }
    }

    private static bool DrawRgbEditor(string label, ref uint rgb, float labelWidth, uint defaultRgb)
    {
        var start = ImGui.GetCursorPosX();
        var available = ImGui.GetContentRegionAvail().X;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var minimum = MaterialText.Measure("#FFFFFF").X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X * 3;
        var resetWidth = MaterialText.Measure(UiText.T("Reset")).X + ImGui.GetStyle().FramePadding.X * 2;
        UiGui.TextUnformatted(label);
        if (available >= labelWidth + gap + minimum + gap + resetWidth)
        { ImGui.SameLine(); ImGui.SetCursorPosX(start + labelWidth + gap); }
        var inlineReset = ImGui.GetContentRegionAvail().X >= minimum + gap + resetWidth;
        var editorWidth = ImGui.GetContentRegionAvail().X - (inlineReset ? gap + resetWidth : 0);
        ImGui.SetNextItemWidth(Math.Max(minimum, Math.Min(220 * MaterialTheme.Metrics.Scale, editorWidth)));
        var value = MaterialColorSettings.Rgb(rgb);
        if (ImGui.ColorEdit3("##" + label, ref value, ImGuiColorEditFlags.DisplayHex | ImGuiColorEditFlags.NoLabel))
            rgb = MaterialColorSettings.ToRgb(value);
        var completed = ImGui.IsItemDeactivatedAfterEdit() || !ImGui.IsAnyItemActive();
        if (inlineReset) ImGui.SameLine();
        ImGui.BeginDisabled(rgb == defaultRgb);
        try
        {
            if (UiGui.SmallButton("Reset##reset-" + label))
            { rgb = defaultRgb; completed = true; }
        }
        finally { ImGui.EndDisabled(); }
        return completed;
    }


    private void DisposeBackgroundGlass()
    {
        backgroundGlass?.Dispose();
        backgroundGlass = null;
        backgroundWasBlurred = false;
    }

    private void ReleaseUiSounds()
    {
        uiSoundPlayer?.Dispose();
        uiSoundPlayer = null;
    }

    private void ReleaseWindowResources()
    {
        DisposeBackgroundGlass();
        ReleaseUiSounds();
        uiFonts?.Dispose();
        uiFonts = null!;
        shapedText?.Dispose();
        shapedText = null!;
        uiText?.ReleaseFontText();
        uiTheme = null!;
        languageOptions = null!;
    }

    private void ReleaseBackgroundGlassResources() => backgroundGlass?.ReleaseResources();

    private void DrawUi()
    {
        RefreshUiText();
        // The native picker can outlive its appearance popup and owner window.
        if (backgroundImagePickerOpen) glassImagePicker.Draw();
        if (!WindowSystem.Windows.Any(window => window.IsOpen))
        {
            ConfigWindow.ReleaseSelectionLists();
            if (uiFonts is not null) ReleaseWindowResources();
            return;
        }

        ApplyWindowFonts();
        ApplyAppearance();
        using var appearance = FrenRiderPresentation.Push(Configuration);
        using var text = uiText.Enter();
        using var shaped = shapedText!.Push();
        if (!uiFonts.Ready)
        {
            backgroundGlass?.EndFrame(false);
            if (!fontIssueLogged && uiFonts.LoadException is { } error)
            {
                Log.Error(error, "[FrenRider] Required UI fonts failed to load.");
                fontIssueLogged = true;
            }
            DrawFontStatus(uiFonts.LoadException is null);
            return;
        }
        if (checkedHindiGeneration != uiFonts.Generation)
        {
            var generation = uiFonts.Generation;
            var hindiAvailable = true;
            foreach (var height in uiFonts.Roles.Select(role => FrenRiderPresentation.FontSizes[(int)role]).Distinct())
                hindiAvailable &= shapedText.Renderer.TryCheckGlyphs(["हिन्दी"], height * ImGuiHelpers.GlobalScale, out _);
            languageOptions.Replace(UiText.Languages.Select(l => new MaterialOption<string>(l.Code, l.Code,
                l.Code == "hi" && !hindiAvailable ? "Hindi (unavailable)" : l.Name, l.Code == "hi" && !hindiAvailable)).ToArray());
            checkedHindiGeneration = generation;
        }
        if (checkedFontGeneration != uiFonts.Generation)
        {
            try
            {
                var generation = uiFonts.Generation;
                foreach (var height in uiFonts.Roles.Select(role => FrenRiderPresentation.FontSizes[(int)role]).Distinct())
                    shapedText.Renderer.CheckGlyphs(uiText.RequiredText, height * ImGuiHelpers.GlobalScale);
                uiFonts.CheckGlyphs(uiText.RequiredText);
                checkedFontGeneration = generation;
            }
            catch (Exception ex)
            {
                backgroundGlass?.EndFrame(false);
                if (!fontIssueLogged) { Log.Error(ex, "[FrenRider] Required UI glyph coverage failed."); fontIssueLogged = true; }
                DrawFontStatus(false);
                return;
            }
        }
        var useGlass = FrenRiderPresentation.BackgroundBlurEnabled(Configuration);
        var useImage = Configuration.UiStylingEnabled && Configuration.UiStyle == FrenRiderUiStyle.Glassmorphism &&
            Configuration.UiGlassBackground == FrenRiderGlassBackground.Image;
        if (useGlass || useImage)
        {
            backgroundGlass ??= new(PluginInterface, Log);
            if (backgroundWasBlurred && !useGlass) backgroundGlass.ReleaseResources();
            backgroundGlass.BeginFrame(useGlass, useImage);
            backgroundGlass.ConfigureImage(TextureProvider, useImage, Configuration.UiGlassImagePath);
            backgroundWasBlurred = useGlass;
        }
        else
        {
            DisposeBackgroundGlass();
        }
        using var glassAppearance = FrenRiderPresentation.Push(Configuration, useGlass || useImage ? backgroundGlass : null);
        using var theme = MaterialTheme.Push(uiTheme, ImGuiHelpers.GlobalScale,
            Configuration.UiStylingEnabled ? MaterialStyleMode.ColorsOnly : MaterialStyleMode.Native);
        using var geometry = new MaterialStyleScope();
        var compact = Configuration.UiCompact;
        var scale = ImGuiHelpers.GlobalScale;
        if (Configuration.UiStylingEnabled)
        {
            geometry.Style(ImGuiStyleVar.WindowPadding, new Vector2(compact ? 12 : 16) * scale);
            geometry.Style(ImGuiStyleVar.ItemSpacing, new Vector2(compact ? 8 : 12, compact ? 6 : 10) * scale);
            geometry.Style(ImGuiStyleVar.FramePadding, new Vector2(compact ? 8 : 12, compact ? 4 : 7) * scale);
            geometry.Style(ImGuiStyleVar.CellPadding, new Vector2(compact ? 8 : 12, compact ? 5 : 8) * scale);
            var rounding = Configuration.UiStyle == FrenRiderUiStyle.Cyberpunk ? 0 : Configuration.UiStyle == FrenRiderUiStyle.Spatial ? 10 : 4;
            geometry.Style(ImGuiStyleVar.FrameRounding, rounding * scale);
            geometry.Style(ImGuiStyleVar.ChildRounding, rounding * scale);
            if (FrenRiderPresentation.Decorated || useGlass)
                geometry.Color(ImGuiCol.WindowBg, Vector4.Zero);
        }
        using var body = uiFonts.Push(UiFontRole.Body);
        using var chrome = MaterialWindowChrome.Push();
        PrepareAppearanceTitleBars();
        foreach (var actions in appearanceTitleBars.Values)
        {
            actions.RefreshVisibility();
            actions.SetLcarsIcons(LcarsActive);
        }
        RefreshLcarsSoundButtons();
        foreach (var window in WindowSystem.Windows) window.AllowBackgroundBlur = false;
        var completed = false;
        try
        {
            DrawAppearanceWindows(WindowSystem, useGlass, WindowSystem.Draw);
            completed = true;
        }
        finally { backgroundGlass?.EndFrame((useGlass || useImage) && completed); }
    }

    internal static void DrawAppearanceWindows(WindowSystem windows, bool useGlass, Action draw)
    {
        var restoreBackground = useGlass
            ? windows.Windows.Where(window => (window.Flags & ImGuiWindowFlags.NoBackground) == 0).ToArray()
            : Array.Empty<Window>();
        try
        {
            foreach (var window in restoreBackground) window.Flags |= ImGuiWindowFlags.NoBackground;
            draw();
        }
        finally
        {
            foreach (var window in restoreBackground) window.Flags &= ~ImGuiWindowFlags.NoBackground;
        }
    }

    private void DrawFontStatus(bool loading)
    {
        using var theme = MaterialTheme.Push(uiTheme, ImGuiHelpers.GlobalScale,
            Configuration.UiStylingEnabled ? MaterialStyleMode.ColorsOnly : MaterialStyleMode.Native);
        using var chrome = MaterialWindowChrome.Push();
        ImGui.SetNextWindowSize(new Vector2(460 * ImGuiHelpers.GlobalScale, 0));
        if (Configuration.UiStylingEnabled)
            fontStatusFold.PreDraw("Fren Rider##FontStatus", null, null, false, prepareFontStatusDecorations);
        else fontStatusFold.PreDraw("Fren Rider##FontStatus", null, null, true);
        var flags = ImGuiWindowFlags.AlwaysAutoResize;
        if (Configuration.UiWindowsLocked) flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        var visible = ImGui.Begin("Fren Rider##FontStatus", flags);
        try
        {
            if (visible)
            {
                if (Configuration.UiStylingEnabled) fontStatusDecorations.Paint();
                FrenRiderPresentation.DrawBackdrop();
                if (appliedLanguage == "hi")
                {
                    ImGui.TextWrapped(loading ? "Loading Hindi UI fonts..." : "Hindi UI fonts are unavailable. See the plugin log.");
                    if (!loading && ImGui.Button("Use English")) { Configuration.UiLanguage = "en"; Configuration.Save(); }
                }
                else MaterialText.TextWrapped(UiText.T(loading ? "Loading UI fonts..." : "UI fonts failed to load. See the plugin log."));
            }
        }
        finally
        {
            ImGui.End();
            if (Configuration.UiStylingEnabled) fontStatusDecorations.Paint();
            fontStatusFold.PostDraw();
            ApplyWindowOpacity(fontStatusOpacity, "Fren Rider##FontStatus");
        }
    }

    private void RefreshUiText()
    {
        var language = UiText.Languages.Any(l => l.Code == Configuration.UiLanguage) ? Configuration.UiLanguage : "en";
        if (uiText?.Language == language) return;
        uiText?.Dispose();
        uiText = new(language, role => uiFonts.Push(role));
    }

    private void ApplyWindowFonts()
    {
        var language = uiText.Language;
        var hasBrand = MainWindow.IsOpen || ConfigWindow.IsOpen || RaidWindow.IsOpen || MagiaMiniWindow.IsOpen;
        if (uiFonts is null || language != appliedLanguage || loadedBrand != hasBrand)
        {
            uiFonts?.Dispose();
            uiFonts = null!;
            if (language != appliedLanguage)
            {
                shapedText?.Dispose();
                shapedText = null!;
            }
            shapedText ??= new(TextureProvider);
            var ranges = uiText.GlyphRanges();
            var atlas = PluginInterface.UiBuilder.CreateFontAtlas(FontAtlasAutoRebuildMode.OnNewFrame, true, "FrenRider UI");
            UiFontRole[] roles = hasBrand
                ? [UiFontRole.Body, UiFontRole.BodyStrong, UiFontRole.Title, UiFontRole.PluginName, UiFontRole.Action]
                : [UiFontRole.Body, UiFontRole.BodyStrong, UiFontRole.Title, UiFontRole.Action];
            uiFonts = new(atlas, ranges, language, PluginInterface.AssemblyLocation.DirectoryName!, roles);
            languageOptions = new(UiText.Languages.Select(l => new MaterialOption<string>(l.Code, l.Code, l.Name)).ToArray());
            appliedLanguage = language;
            loadedBrand = hasBrand;
            checkedFontGeneration = -1;
            checkedHindiGeneration = -1;
            fontIssueLogged = false;
        }
    }

    private void ApplyAppearance()
    {
        var savedColors = Configuration.UiColors ?? new MaterialColorSettings();
        if (savedColors != appliedSavedColors)
        {
            colorDraft = savedColors;
            appliedSavedColors = savedColors;
        }
        var surface = (Configuration.UiStyle, Configuration.UiGlassColors, Configuration.UiSpatialColors,
            Configuration.UiCyberpunkColors, Configuration.UiLcarsBackgroundRgb, Configuration.UiLcarsBar1Rgb,
            Configuration.UiLcarsBar2Rgb, Configuration.UiLcarsBar3Rgb);
        if (uiTheme is null || (Configuration.UiAccentRgb & 0xFFFFFF) != appliedAccent || colorDraft != appliedColors
            || !appliedSurfaceReady || surface != appliedSurface)
        {
            appliedAccent = Configuration.UiAccentRgb & 0xFFFFFF;
            appliedColors = colorDraft;
            appliedSurface = surface;
            appliedSurfaceReady = true;
            uiTheme = FrenRiderPresentation.Theme(Configuration);
            uiTheme.Feedback = PlayLcarsSound;
            var color = FrenRiderPresentation.Rgb(appliedAccent);
            accentDraft = new(color.X, color.Y, color.Z);
        }
        uiTheme.HighlightContrastPercent = Configuration.UiHighlightContrastPercent;
        if (LcarsActive || Configuration.UiStyle != FrenRiderUiStyle.Classic)
            uiTheme.Density = Configuration.UiCompact ? MaterialDensity.Compact : MaterialDensity.Standard;
        if (!LcarsActive || Configuration.UiLcarsSoundsMuted) ReleaseUiSounds();
    }

    internal void DrawAppearanceSelector()
    {
        DrawAccentSelector();
        ImGui.SameLine();
        DrawLanguageSelector();
    }

    internal void DrawAccentSelector()
    {
        DrawTitleColour();
    }

    internal void DrawLanguageSelector()
    {
        var language = appliedLanguage;
        using var controls = MaterialControls.Push(FrenRiderPresentation.Controls(Configuration.UiCompact ? 28 : 32, 18));
        if (!MaterialAppearanceSelector.DrawLanguage("appearance", ref language, languageOptions, languageWidth: 140)) return;
        Configuration.UiLanguage = language;
        Configuration.Save();
    }

    internal void DrawCompactSelector()
    {
        var compact = Configuration.UiCompact;
        if (ImGui.Checkbox("C", ref compact)) { Configuration.UiCompact = compact; Configuration.Save(); }
        if (ImGui.IsItemHovered()) MaterialText.SetTooltip(UiText.T("Compact mode"));
    }

    private void OnFrenRiderEnabledChanged(bool enabled)
    {
        if (enabled)
            RefreshEffectiveActivation();
        else
        {
            wasEffectivelyEnabled = false;
            dutyWaitSuspended = false;
            ApplyEffectiveActivation(false);
        }
    }

    private void RefreshEffectiveActivation()
    {
        if (IsFrenRiderRunActive && startupCastingSettingsPending
            && ConfigManager.TryGetActiveConfig(out var startupProfile)
            && startupProfile != null)
        {
            startupCastingSettingsPending = false;
            BossModActionTweaksService.ApplyDontMoveWhileCastingOnLoad(Configuration.DontMoveWhileCasting);
        }
        var enabled = IsFrenRiderRunActive;
        if (enabled == wasEffectivelyEnabled) return;
        wasEffectivelyEnabled = enabled;
        var providerMissing = !enabled && IsFrenRiderEffectivelyEnabled;
        if (!enabled && (IsWaitingForDuty || providerMissing))
            SuspendAutomaticForDutyWait(preserveUtility: providerMissing);
        else
        {
            dutyWaitSuspended = false;
            ApplyEffectiveActivation(enabled);
        }
    }

    private void SuspendAutomaticForDutyWait(bool preserveUtility)
    {
        // Do not use disable/restore: that can restore external follow or AI ON.
        // This transition is reached only after this instance activated automatic work.
        dutyWaitSuspended = true;
        if (!preserveUtility)
        {
            RaidModeService.Disable();
            AutomationService.SuspendAutomatic();
            chocoboSkills.SuspendAutomatic();
            chocoboFood.SuspendAutomatic();
            chocoboExploration.SuspendAutomatic();
        }
        PartyService.SuspendAutomatic();
        FollowService.SuspendForActivation();
        MountService.PreemptFarChase("waiting for duty");
        MountService.ResetFateClingHold();
        RespawnService.ResetForDisable();
        PhoenixDownRecoveryService.Reset();
        DutyInteractService.StopForDisable();
        FrenTeleportService.StopForDisable();
        ExitBehaviourService.StopForDisable();
        BossModActionTweaksService.ResetRecovery();
        AutoDutyDetectionService.HandleFrenRiderDisabled();
        CombatService.RefreshDutyOnlyCombatHold();
        // Issued ADS repair/desynth and vanilla follow lack a qualified owned stop.
    }

    private void ApplyEffectiveActivation(bool enabled)
    {
        if (enabled && !IsFrenRiderRunActive) return;
        if (!enabled) RaidModeService?.Disable();
        Log.Information($"[FrenRider] FrenRider enabled state changed to: {enabled}");
        BossModConflictWarningService.Update(enabled);
        AdsIntegrationService.ResetHandoff();
        
        if (enabled)
        {
            AdsIntegrationService.Update(forceOwnershipRefresh: true);
            var allowCombatSetup = CombatService.PrepareForEnableCombatSetup();

           // Trigger AutoDuty check when FrenRider is enabled
            Log.Information("[FrenRider] Triggering AutoDuty detection check");
            
            // Force an immediate detection check first
            AutoDutyDetectionService.ForceCheck();
            Log.Information($"[FrenRider] AutoDuty detected after enable check: {AutoDutyDetectionService.IsAutoDutyDetected()}");
			//instead we stil just kill it outright.
			//commandManager?.ProcessCommand("/xldisableplugin AutoDuty");
			//commandManager?.ProcessCommand("/echo hi");

            if (allowCombatSetup && IsFrenRiderRunActive)
            {
                CaptureExternalAutomationSnapshot("FrenRider enabled");

                Log.Information("[FrenRider] Applying one-time BossMod follow defaults on enable");
                CombatService.ApplyBossModFollowStartupDefaults();

                Log.Information("[FrenRider] Applying current BossMod preset selection");
                CombatService.ApplyPresetSelection("FrenRider enabled");
            }
            else
            {
                Log.Information($"[FrenRider][DutyAuthority] Skipped enable-time combat setup: {CombatService.StateDetail}.");
            }

            if (!IsFrenRiderRunActive) return;
            var obstacleConfig = ConfigManager.GetActiveConfig();
            AutorotIpcService.SendBossModAiCommand(
                obstacleConfig.ObstacleMapsOn
                    ? "/bmrai obstaclemaps on"
                    : "/bmrai obstaclemaps off", CommandManager.ProcessCommand,
                CombatService.GetConfiguredRotationProvider(obstacleConfig));
        }
        else
        {
            System.Threading.Interlocked.Increment(ref chocoboRequestGeneration);
            chocoboExploration.Stop("FrenRider disabled");
            CancelChocoboSkillSession();
            CancelChocoboFoodSession();
            CancelChocoboPurchaseSession();
            BossModActionTweaksService.ResetRecovery();
            CoppeliaPowerlevelLeaseService.HandleManualFrenRiderDisable();
            AdsHyperFocusLeaseService.HandleManualFrenRiderDisable();
            MountService.PreemptFarChase("disabled");
            MountService.ResetFateClingHold();
            RespawnService.ResetForDisable();
            PhoenixDownRecoveryService.Reset();
            DutyInteractService.StopForDisable();
            AutomationService.StopForDisable();
            FrenTeleportService.StopForDisable();
            ExitBehaviourService.StopForDisable();
            AutoDutyDetectionService.HandleFrenRiderDisabled();
            CombatService.ReleaseQuestingRsrAggroForDeparture("FrenRider disabled");
            CombatService.ReleaseDungeonRsrAggroForDeparture("FrenRider disabled");
            ExternalAutomationCleanupService.Cleanup(
                ConfigManager.GetActiveConfig(),
                GetCleanupAccountId(),
                GetCleanupCharacterKey(),
                "FrenRider disabled");
            CombatService.ClearExternalAutomationRuntimeState("FrenRider disabled cleanup");
            FollowService.StopForDisable();
        }
    }

    internal void CaptureExternalAutomationSnapshot(string reason)
    {
        var config = ConfigManager.GetActiveConfig();
        if (config.Enabled)
            AutorotIpcService.PrepareOwnedBossModSettings(CombatService.GetConfiguredRotationProvider(config),
                GetCleanupAccountId(), GetCleanupCharacterKey(), config);
        ExternalAutomationCleanupService.CaptureIfMissing(GetCleanupAccountId(), GetCleanupCharacterKey(), reason);
    }

    private void EndCombatSettingsSession()
    {
        var config = ConfigManager.GetActiveConfig();
        CombatService.ReleaseQuestingRsrAggroForDeparture("combat settings session departure");
        CombatService.ReleaseDungeonRsrAggroForDeparture("combat settings session departure");
        if (ExternalAutomationCleanupService.TryGetSnapshot(GetCleanupAccountId(), GetCleanupCharacterKey(), out _))
            ExternalAutomationCleanupService.Cleanup(config, GetCleanupAccountId(), GetCleanupCharacterKey(), "combat settings session departure");
        else
            AutorotIpcService.ReleaseOwnedBossModSettings(config.CleanupMode == FrenRiderCleanupMode.TurnEverythingOff);
        CombatService.ClearExternalAutomationRuntimeState("combat settings session departure");
    }

    private void OnDutyCompleted(Dalamud.Game.DutyState.IDutyStateEventArgs args)
        => CombatService.ReleaseDungeonRsrAggroForDeparture("native duty completion");

    internal void MarkWrathAutoStartedByFrenRider(string reason)
    {
        ExternalAutomationCleanupService.MarkWrathAutoStarted(GetCleanupAccountId(), GetCleanupCharacterKey(), reason);
    }

    private string GetCleanupAccountId()
        => string.IsNullOrWhiteSpace(ConfigManager.CurrentAccountId) ? "unknown-account" : ConfigManager.CurrentAccountId;

    private string GetCleanupCharacterKey()
        => string.IsNullOrWhiteSpace(ConfigManager.ActiveCharacterKey) ? "inactive-character" : ConfigManager.ActiveCharacterKey;

    private bool TrySetDtrVisibility(string args)
    {
        var command = args.Trim();
        var show = command.Equals("dtron", StringComparison.OrdinalIgnoreCase);
        if (!show && !command.Equals("dtroff", StringComparison.OrdinalIgnoreCase))
            return false;

        Configuration.DtrBarEnabled = show;
        Configuration.Save();
        UpdateDtrBar();
        return true;
    }

    private void OnCommand(string command, string args)
    {
        if (TrySetDtrVisibility(args)) return;
        if (TryApplyWindowCommand(Configuration, args)) { Configuration.Save(); return; }
        MainWindow.Toggle();
    }

    internal static bool TryApplyWindowCommand(Configuration configuration, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "lock": configuration.UiWindowsLocked = true; return true;
            case "unlock": configuration.UiWindowsLocked = false; return true;
            case "style": case "styling": configuration.UiStylingEnabled = !configuration.UiStylingEnabled; return true;
            case "style on": case "styling on": configuration.UiStylingEnabled = true; return true;
            case "style off": case "styling off": configuration.UiStylingEnabled = false; return true;
            default: return false;
        }
    }

    internal static bool TryApplyActivationCommand(ConfigManager manager, string arguments)
    {
        var argument = arguments.Trim().ToLowerInvariant();
        if (argument is not ("on" or "off" or "stop"))
            return false;

        manager.SetFrenRiderEnabled(argument == "on");
        return true;
    }

    internal string ChocoboProbeStatus => chocoboExploration.IsSkillPreparation ? chocoboSkills.Status
        : chocoboExploration.IsActive ? "Companion discovery is running"
        : chocoboExploration.PendingReload ? "Waiting for character readiness" : "No Companion discovery is pending";

    internal string ChocoboSkillStatus => chocoboSkills.Status;
    internal bool IsChocoboSkillAllocationActive => chocoboSkills.IsActive;
    internal void OpenChocoboSettings() => ConfigWindow.OpenChocoboTesting();

    internal void AllocateChocoboSkills()
    {
        var generation = System.Threading.Volatile.Read(ref chocoboSkillRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() =>
        {
            if (generation == System.Threading.Volatile.Read(ref chocoboSkillRequestGeneration))
                chocoboSkills.Start();
        });
    }

    internal void StopChocoboSkills()
    {
        System.Threading.Interlocked.Increment(ref chocoboSkillRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() => chocoboSkills.Stop());
    }

    internal void CheckAutomaticChocoboSkills() => chocoboSkills.CheckAutomatic();

    internal string ChocoboFoodStatus => chocoboFood.Status;

    internal void FeedChocoboNow()
    {
        var generation = System.Threading.Volatile.Read(ref chocoboFoodRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() =>
        {
            if (generation == System.Threading.Volatile.Read(ref chocoboFoodRequestGeneration))
                chocoboFood.Start();
        });
    }

    internal void StopChocoboFeeding()
    {
        System.Threading.Interlocked.Increment(ref chocoboFoodRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() => chocoboFood.Stop());
    }

    internal void CheckAutomaticChocoboFood() => chocoboFood.CheckAutomatic();

    internal string ChocoboPurchaseStatus => chocoboPurchase.Status;

    internal void PurchaseChocoboGreensNow() => PurchaseChocoboStock(food: false);
    internal void PurchaseChocoboFoodNow() => PurchaseChocoboStock(food: true);

    private void PurchaseChocoboStock(bool food)
    {
        var generation = System.Threading.Volatile.Read(ref chocoboPurchaseRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() =>
        {
            if (generation != System.Threading.Volatile.Read(ref chocoboPurchaseRequestGeneration)
                || !ConfigManager.TryGetActiveConfig(out var active) || active == null) return;
            chocoboPurchase.Start(food ? active.ChocoboFoodItemId : (int)GameHelpers.GysahlGreensItemId,
                food ? active.ChocoboFoodStockTarget : active.ChocoboGreensStockTarget);
        });
    }

    internal void StopChocoboPurchasing()
    {
        System.Threading.Interlocked.Increment(ref chocoboPurchaseRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() => chocoboPurchase.Stop());
    }

    private void CancelChocoboPurchaseSession()
    {
        System.Threading.Interlocked.Increment(ref chocoboPurchaseRequestGeneration);
        chocoboPurchase.Stop("Companion purchase cancelled: context, profile, or shop session changed.");
    }

    private bool CanPurchaseChocobo()
        => (chocoboPurchase.HasOwnedFlow ? CanContinueOwnedChocoboPurchase() : CanUseCompanionActions(allowOwnedShop: true))
            && !Condition[ConditionFlag.RidingPillion]
            && !chocoboExploration.IsActive && !chocoboExploration.PendingReload
            && !chocoboSkills.IsActive && !chocoboFood.IsActive;

    private bool CanContinueOwnedChocoboPurchase()
        => ClientState.IsLoggedIn && PlayerState.ContentId != 0
            && !Condition[ConditionFlag.InCombat] && !Condition[ConditionFlag.LoggingOut]
            && !Condition[ConditionFlag.BoundByDuty] && !Condition[ConditionFlag.BoundByDuty56]
            && (chocoboPurchase.AllowsOwnedTravel
                || !Condition[ConditionFlag.Mounted] && !Condition[ConditionFlag.Mounting71])
            && !Condition[ConditionFlag.OccupiedInCutSceneEvent]
            && (chocoboPurchase.AllowsOwnedTravel && IsAreaTransitionActive()
                || ObjectTable.LocalPlayer is { CurrentHp: > 0 } player
                    && (!player.IsCasting || chocoboPurchase.AllowsOwnedTravel))
            && !AdsIntegrationService.ShouldPauseDutySystems && !AutomationService.IsRepairFlowActive
            && !CoppeliaPowerlevelLeaseService.ShouldSuppressCompanionAutoSummon
            && !PhoenixDownRecoveryService.HoldActions && !PhoenixDownRecoveryService.HoldMovement;

    private void CancelChocoboFoodSession()
    {
        System.Threading.Interlocked.Increment(ref chocoboFoodRequestGeneration);
        chocoboFood.Stop("Companion feeding cancelled: context or profile changed.");
    }

    private void CancelChocoboSkillSession()
    {
        System.Threading.Interlocked.Increment(ref chocoboSkillRequestGeneration);
        chocoboSkills.Stop("Skill allocation cancelled: context or profile changed.", contextChanged: true);
    }

    private bool CanAllocateChocoboSkills()
        => CanUseCompanionActions()
            && (!chocoboExploration.IsActive || chocoboExploration.IsSkillPreparation)
            && !chocoboExploration.PendingReload
            && (!chocoboSkills.IsActive || chocoboExploration.IsSkillPreparation)
            && !chocoboFood.IsActive && !chocoboPurchase.HasOwnedFlow;

    private bool CanFeedChocobo()
        => CanUseCompanionActions() && !Condition[ConditionFlag.RidingPillion]
            && !chocoboExploration.IsActive && !chocoboExploration.PendingReload && !chocoboSkills.IsActive
            && !chocoboPurchase.HasOwnedFlow;

    private bool CanUseCompanionActions(bool allowOwnedShop = false)
        => ClientState.IsLoggedIn && ObjectTable.LocalPlayer is { IsCasting: false, CurrentHp: > 0 }
            && !Condition[ConditionFlag.InCombat] && !Condition[ConditionFlag.LoggingOut]
            && !Condition[ConditionFlag.BetweenAreas] && !Condition[ConditionFlag.BetweenAreas51]
            && !Condition[ConditionFlag.BoundByDuty] && !Condition[ConditionFlag.BoundByDuty56]
            && !Condition[ConditionFlag.Mounted] && !Condition[ConditionFlag.Mounting71]
            && !Condition[ConditionFlag.OccupiedInCutSceneEvent]
            && (allowOwnedShop || (!Condition[ConditionFlag.OccupiedInQuestEvent]
                && !Condition[ConditionFlag.Occupied33] && !Condition[ConditionFlag.Occupied39]))
            && !AdsIntegrationService.ShouldPauseDutySystems && !AutomationService.IsUtilityGateActive
            && !CoppeliaPowerlevelLeaseService.ShouldSuppressCompanionAutoSummon
            && !PhoenixDownRecoveryService.HoldActions && !PhoenixDownRecoveryService.HoldMovement;

    internal void SetChocoboProbeAfterReload(bool selected)
    {
        if (Configuration.ChocoboProbeAfterReload == selected) return;
        Configuration.ChocoboProbeAfterReload = selected;
        Configuration.Save();
        if (!selected) System.Threading.Interlocked.Increment(ref chocoboRequestGeneration);
        var generation = System.Threading.Volatile.Read(ref chocoboRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() =>
        {
            if (generation == System.Threading.Volatile.Read(ref chocoboRequestGeneration))
                chocoboExploration.SelectionChanged(selected);
        });
    }

    internal void RunChocoboProbe()
    {
        var generation = System.Threading.Volatile.Read(ref chocoboRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() =>
        {
            if (generation == System.Threading.Volatile.Read(ref chocoboRequestGeneration)
                && !chocoboSkills.IsActive && !chocoboFood.IsActive && !chocoboPurchase.HasOwnedFlow)
                chocoboExploration.Start();
        });
    }

    internal void StopChocoboProbe()
    {
        System.Threading.Interlocked.Increment(ref chocoboRequestGeneration);
        _ = Framework.RunOnFrameworkThread(() => chocoboExploration.Stop("explicit stop"));
    }

    private void OnAliasCommand(string command, string args)
    {
        if (TrySetDtrVisibility(args)) return;
        if (TryApplyWindowCommand(Configuration, args)) { Configuration.Save(); return; }
        if (TryApplyActivationCommand(ConfigManager, args)) return;
        var arg = args.Trim().ToLowerInvariant();
        if (arg == "testchocobo")
        {
            ConfigWindow.OpenChocoboTesting();
        }
        else if (arg == "testchocobo on" || arg == "testchocobo off")
        {
            SetChocoboProbeAfterReload(arg == "testchocobo on");
            ConfigWindow.OpenChocoboTesting();
        }
        else if (arg == "testchocobo run")
        {
            RunChocoboProbe();
        }
        else if (arg == "testchocobo stop")
        {
            StopChocoboProbe();
        }
        else if (arg == "settings" || arg == "s")
        {
            ConfigWindow.Toggle();
        }
        else if (arg == "mini" || arg == "m")
        {
            MagiaMiniWindow.Toggle();
        }
        else if (arg == "debug")
        {
            var config = ConfigManager.GetActiveConfig();
            config.DebugMode = !config.DebugMode;
            ConfigManager.SaveCurrentAccount();
            ReportToChatAndLog($"FrenRider debug controls: {(config.DebugMode ? "ON" : "OFF")}");
        }
        else if (arg == "testvideo")
        {
            Log.Information("[FrenRider] Testing video availability...");
            var available = VideoPlaybackService.CheckVideoAvailability();
            Log.Information($"[FrenRider] Videos available: {available}");
            
            var enablePath = VideoPlaybackService.GetEmbeddedVideoPath("1.mp4");
            var disablePath = VideoPlaybackService.GetEmbeddedVideoPath("2.mp4");
            Log.Information($"[FrenRider] Enable video path: {enablePath}");
            Log.Information($"[FrenRider] Disable video path: {disablePath}");
            
            if (!string.IsNullOrEmpty(enablePath))
            {
                Log.Information("[FrenRider] Playing test enable video...");
                _ = VideoPlaybackService.PlayVideo(enablePath);
            }
        }
        else if (arg == "testautoduty")
        {
            Log.Information("[FrenRider] Testing AutoDuty detection...");
            var isDetected = AutoDutyDetectionService.IsAutoDutyDetected();
            Log.Information($"[FrenRider] AutoDuty detected: {isDetected}");
            
            if (isDetected)
            {
                Log.Information("[FrenRider] AutoDuty detected - showing warning window");
                AutoDutyDetectionService.ForceShowWarning();
            }
            else
            {
                Log.Information("[FrenRider] AutoDuty not detected - cannot show warning window");
            }
        }
        else if (arg == "resetautoduty")
        {
            Log.Information("[FrenRider] Resetting AutoDuty detection state");
            AutoDutyDetectionService.ResetWarning();
            Log.Information("[FrenRider] AutoDuty detection state reset");
        }
        else
        {
            MainWindow.Toggle();
        }
    }

    private void OnLoginEvent()
    {
        // Don't run OnLogin here - Login event fires off main thread.
        // Instead, set a delay so OnFrameworkUpdate picks it up.
        loginDetectionDelay = 3;
    }

    private void OnLogin()
    {
        try
        {
            var charName = ObjectTable.LocalPlayer?.Name.ToString() ?? "";
            var worldName = ObjectTable.LocalPlayer?.HomeWorld.Value.Name.ToString() ?? "";
            if (!string.IsNullOrEmpty(charName) && !string.IsNullOrEmpty(worldName))
            {
                var characterKey = $"{charName}@{worldName}";
                var contentId = PlayerState.ContentId;
                Log.Information($"OnLogin: Character={characterKey}, ContentId={contentId:X16}");
                if (ConfigManager.TryReadLauncherAccountId(out var launcherAccountId))
                {
                    ConfigManager.EnsureAccountSelected(launcherAccountId, characterKey, charName);
                }
                else
                {
                    ConfigManager.EnsureAccountSelected(null, characterKey, charName);
                }

                ConfigManager.EnsureCharacterExists(charName, worldName);

                if (!string.IsNullOrWhiteSpace(ConfigManager.ActiveCharacterKey))
                {
                    Configuration.LastAccountId = ConfigManager.CurrentAccountId;
                    Configuration.Save();
                    Log.Information($"Character detected: {ConfigManager.ActiveCharacterKey} -> Account {ConfigManager.CurrentAccountId}");
                }
                else
                {
                    Log.Warning($"OnLogin: No active profile resolved for {charName}@{worldName}");
                }
            }
            else
            {
                ConfigManager.ClearActiveCharacter();
                PhoenixDownRecoveryService.Reset();
                Log.Warning($"OnLogin: Missing data - charName={charName}, worldName={worldName}");
            }
        }
        catch (Exception ex)
        {
            ConfigManager.ClearActiveCharacter();
            Log.Error($"Error during login detection: {ex.Message}");
        }
    }

    private void OnCompanionSuiteDependenciesChanged(IActivePluginsChangedEventArgs args)
    {
        if (args.AffectedInternalNames.Any(name => name is "BMRVariantLoader" or "BossModReborn" or "GodMod" or "BossMod"))
            System.Threading.Volatile.Write(ref companionSuiteCheckPending, 1);
    }

    private void OnFrameworkUpdate(IFramework fw)
    {
        var updateStopwatch = Stopwatch.StartNew();
        var slowestSection = "none";
        var slowestMs = 0d;

        void Measure(string section, Action action)
        {
            var sectionStopwatch = Stopwatch.StartNew();
            action();
            sectionStopwatch.Stop();

            var elapsedMs = sectionStopwatch.Elapsed.TotalMilliseconds;
            if (elapsedMs > slowestMs)
            {
                slowestMs = elapsedMs;
                slowestSection = section;
            }
        }

        try
        {
            if (System.Threading.Interlocked.Exchange(ref companionSuiteCheckPending, 0) != 0
                && AutomationProvider is { } provider)
                AutorotIpcService.EnsureCompanionSuite(provider);

            Measure("dtr", UpdateDtrBar);
            if (IsFrenRiderEffectivelyEnabled)
                Measure("dad-questionable-settings", DadIPC.UpdateQuestionableDutySettings);
            Measure("zone", ZoneService.Update);
            Measure("effective-activation", RefreshEffectiveActivation);
            if (IsFrenRiderEffectivelyEnabled)
                Measure("raid-mode", RaidModeService.Update);
            Measure("ads-readiness", AdsIntegrationService.ObserveHandoffReadiness);
            if (IsFrenRiderRunActive)
                Measure("casting-recovery", BossModActionTweaksService.UpdateRecovery);
            Measure("coppelia-powerlevel-lease", CoppeliaPowerlevelLeaseService.Update);
            Measure("ads-hyper-focus-lease", AdsHyperFocusLeaseService.Update);

            // Detect logout before any transition early-return so stale active state
            // cannot survive while the client is between areas.
            if (ClientState.IsLoggedIn && !wasLoggedIn)
            {
                wasLoggedIn = true;
                loginDetectionDelay = 3; // Wait a few frames for LocalPlayer to be ready
            }
            else if (!ClientState.IsLoggedIn && wasLoggedIn)
            {
                chocoboExploration.Stop("logout", restore: false);
                CancelChocoboSkillSession();
                CancelChocoboFoodSession();
                CancelChocoboPurchaseSession();
                EndCombatSettingsSession();
                PhoenixDownRecoveryService.Reset();
                MountService.ResetFateClingHold();
                wasLoggedIn = false;
                loginDetectionDelay = 0;
                ConfigManager.ClearActiveCharacter();
            }

            if (ClientState.IsLoggedIn && Condition[ConditionFlag.LoggingOut])
            {
                chocoboExploration.Stop("logging out", restore: false);
                CancelChocoboSkillSession();
                CancelChocoboFoodSession();
                CancelChocoboPurchaseSession();
                if (!loggingOutCleanupDone)
                {
                    EndCombatSettingsSession();
                    loggingOutCleanupDone = true;
                }
                return;
            }
            loggingOutCleanupDone = false;

            if (dutyWaitSuspended && IsWaitingForDuty)
                Measure("duty-only-combat-hold", CombatService.RefreshDutyOnlyCombatHold);

            if (IsAreaTransitionActive())
            {
                chocoboExploration.Stop("area transition", restore: false);
                CancelChocoboSkillSession();
                CancelChocoboFoodSession();
                if (chocoboPurchase.AllowsOwnedTravel) chocoboPurchase.Tick();
                else CancelChocoboPurchaseSession();
                PhoenixDownRecoveryService.Reset();
                BeastCaptureService.Suspend();
                BossModActionTweaksService.ResetRecovery();
                FrenTeleportService.ResetForAreaTransition();
                FollowService.ResetForAreaTransition();
                MountService.PreemptFarChase("area transition");
                MountService.ResetFateClingHold();
                RespawnService.ResetForAreaTransition();
                return;
            }

            if (loginDetectionDelay > 0)
            {
                loginDetectionDelay--;
                if (loginDetectionDelay == 0)
                    Measure("login", OnLogin);
            }

            RefreshEffectiveActivation();

            Measure("chocobo-discovery", () =>
            {
                if (chocoboExploration.PendingReload)
                {
                    try { chocoboExploration.TickReload(!chocoboPurchase.HasOwnedFlow && ConfigManager.TryGetLocalActiveConfig(out _)); }
                    catch (Exception ex)
                    {
                        chocoboExploration.Stop($"reload registration failed: {ex.GetType().Name}", restore: false);
                    }
                }
                chocoboExploration.Tick();
            });

            // Update fren tracking
            Measure("fren-tracker", FrenTracker.Update);
            Measure("coppelia-powerlevel-lease", CoppeliaPowerlevelLeaseService.Update);
            Measure("ads-hyper-focus-lease", AdsHyperFocusLeaseService.Update);

            // Check for plugin enable/disable state changes
            var config = ConfigManager.GetActiveConfig();
            var effectivelyEnabled = IsFrenRiderEffectivelyEnabled;
            Measure("bossmod-conflict-warning", () => BossModConflictWarningService.Update(effectivelyEnabled));
            if (config != null)
            {
                Measure("config-state", () =>
                {
                    // YesAlready pause/unpause on enable/disable
                    if (effectivelyEnabled && !YesAlreadyIPC.IsPaused)
                    {
                        YesAlreadyIPC.Pause();
                    }
                    else if (!effectivelyEnabled && YesAlreadyIPC.IsPaused)
                    {
                        YesAlreadyIPC.Unpause();
                    }

                    if (Configuration.VideoNotificationsEnabled && config.Enabled != wasPluginEnabled)
                    {
                        Log.Debug($"[FrenRider] Video notifications enabled, state changed: {wasPluginEnabled} -> {config.Enabled}");

                        if (config.Enabled)
                        {
                            // Plugin was just enabled - play enable video
                            var enableVideoPath = VideoPlaybackService.GetEmbeddedVideoPath("1.mp4");
                            Log.Debug($"[FrenRider] Enable video path: {enableVideoPath}");
                            if (!string.IsNullOrEmpty(enableVideoPath))
                            {
                                Log.Information("[FrenRider] Playing enable video...");
                                _ = VideoPlaybackService.PlayVideo(enableVideoPath);
                            }
                            else
                            {
                                Log.Warning("[FrenRider] Enable video not found");
                            }
                        }
                        else
                        {
                            // Plugin was just disabled - play disable video
                            var disableVideoPath = VideoPlaybackService.GetEmbeddedVideoPath("2.mp4");
                            Log.Debug($"[FrenRider] Disable video path: {disableVideoPath}");
                            if (!string.IsNullOrEmpty(disableVideoPath))
                            {
                                Log.Information("[FrenRider] Playing disable video...");
                                _ = VideoPlaybackService.PlayVideo(disableVideoPath);
                            }
                            else
                            {
                                Log.Warning("[FrenRider] Disable video not found");
                            }
                        }
                        wasPluginEnabled = config.Enabled;
                    }
                    else if (!Configuration.VideoNotificationsEnabled)
                    {
                        // Reset tracking when video notifications are disabled (only when it changes from enabled to disabled)
                        if (wasPluginEnabled != config.Enabled)
                        {
                            wasPluginEnabled = config.Enabled;
                            Log.Debug("[FrenRider] Video notifications disabled, resetting tracking");
                        }
                    }
                });
            }

            // Resolve ADS/utility state, then establish combat authority before
            // ADS pauses FrenRider's movement and other duty systems.
            if (IsFrenRiderEffectivelyEnabled)
                Measure("ads-integration", AdsIntegrationService.Update);
            Measure("ads-reflection", () => AdsReflectionIpcService.Update());
            Measure("utility-gate", AutomationService.UpdateUtilityGate);
            if (IsFrenRiderRunActive)
                Measure("phoenix-down-recovery", PhoenixDownRecoveryService.Update);
            Measure("chocobo-skills", chocoboSkills.Tick);
            Measure("chocobo-food", chocoboFood.Tick);
            Measure("chocobo-purchase", chocoboPurchase.Tick);
            Measure("job-stone-equip", () => AutomationService.UpdateJobStoneEquip(
                chocoboPurchase.HoldsMovement || PhoenixDownRecoveryService.HoldMovement));
            if (!IsFrenRiderRunActive)
            {
                if (!IsFrenRiderEffectivelyEnabled)
                    AutomationService.SuspendAutomatic();
                else if (config != null && !chocoboPurchase.HoldsMovement && !PhoenixDownRecoveryService.HoldMovement)
                    Measure("companion-care", () => AutomationService.UpdateCompanionCare(config));
                PartyService.SuspendAutomatic();
                return;
            }
            Measure("fate-cling-hold", MountService.RefreshFateClingHold);
            if (!PhoenixDownRecoveryService.HoldActions)
                Measure("combat", CombatService.Update);
            if (!PhoenixDownRecoveryService.HoldMovement)
            {
                Measure("beast-capture", BeastCaptureService.Update);
                Measure("casting-recovery", BossModActionTweaksService.UpdateRecovery);
            }

            if (chocoboPurchase.HoldsMovement)
                return; // Hold local teleport, dialogs and movement for the owned restock operation.
            if (!IsFrenRiderEffectivelyEnabled) return;
            Measure("fren-teleport", FrenTeleportService.Update);
            Measure("auto-yes", AutoYesService.Update);
            Measure("respawn", RespawnService.Update);
            if (PhoenixDownRecoveryService.HoldMovement)
                return;
            Measure("fate-sync", FateSyncService.Update);
            Measure("duty-coffer-policy", DutyInteractService.ApplyCofferPolicy);
            if (!IsFrenRiderEffectivelyEnabled) return;
            Measure("follow", FollowService.Update);
            Measure("mount", MountService.Update);
            Measure("automation", AutomationService.Update);
            if (chocoboPurchase.HoldsMovement) return;
            Measure("formation", FormationService.Update);
            Measure("party", PartyService.Update);
            Measure("duty-interact", DutyInteractService.Update);
            Measure("exit", ExitBehaviourService.Update);
        }
        finally
        {
            updateStopwatch.Stop();
            ReportFrameworkHitch(updateStopwatch.Elapsed.TotalMilliseconds, slowestSection, slowestMs);
        }
    }

    private static bool IsAreaTransitionActive()
        => Condition[ConditionFlag.BetweenAreas] || Condition[ConditionFlag.BetweenAreas51];

    private void ReportFrameworkHitch(double elapsedMs, string slowestSection, double slowestMs)
    {
        lastSlowUpdateMs = elapsedMs;
        lastSlowUpdateSource = slowestSection;
        if (elapsedMs < 100d)
            return;

        var now = DateTime.UtcNow;
        if (now < nextFrameworkHitchLogUtc)
            return;

        nextFrameworkHitchLogUtc = now.AddSeconds(5);
        var config = ConfigManager.GetActiveConfig();
        Log.Warning(
            "[FrenRider][HITCH] framework update slow elapsedMs={ElapsedMs:0.0}; slowSection={SlowSection}; slowSectionMs={SlowSectionMs:0.0}; transition={Transition}; enabled={Enabled}; zone={Zone}; territory={Territory}.",
            elapsedMs,
            slowestSection,
            slowestMs,
            IsAreaTransitionActive(),
            config?.Enabled ?? false,
            ZoneService.CurrentZone,
            ZoneService.TerritoryId);
    }

    public void SetupDtrBar()
    {
        try
        {
            dtrEntry = DtrBar.Get("Fren Rider");
            dtrEntry.Shown = Configuration.DtrBarEnabled;
            dtrEntry.Text = new SeString(new TextPayload(uiText.Language == "hi" ? "FR: Off" : uiText.Label("FR: Off")));
            dtrEntry.OnClick = (_) =>
            {
                var cfg = ConfigManager.GetActiveConfig();
                ConfigManager.SetFrenRiderEnabled(!cfg.Enabled);
            };
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to setup DTR bar: {ex.Message}");
        }
    }

    public void UpdateDtrBar()
    {
        if (dtrEntry == null) return;

        dtrEntry.Shown = Configuration.DtrBarEnabled;
        if (!Configuration.DtrBarEnabled) return;

        var config = ConfigManager.GetActiveConfig();

        // DTR modes: 0=text-only, 1=icon+text, 2=icon-only
        var iconEnabled = string.IsNullOrEmpty(Configuration.DtrIconEnabled) ? "\uE044" : Configuration.DtrIconEnabled;
        var iconDisabled = string.IsNullOrEmpty(Configuration.DtrIconDisabled) ? "\uE04C" : Configuration.DtrIconDisabled;
        var glyph = config.Enabled ? iconEnabled : iconDisabled;

        switch (Configuration.DtrBarMode)
        {
            case 1: // icon+text
                dtrEntry.Text = new SeString(new TextPayload($"{glyph} FR"));
                break;
            case 2: // icon-only
                dtrEntry.Text = new SeString(new TextPayload(glyph));
                break;
            default: // text-only
                var statusKey = config.Enabled ? "FR: On" : "FR: Off";
                var statusText = uiText.Language == "hi" ? statusKey : uiText.Label(statusKey);
                dtrEntry.Text = new SeString(new TextPayload(statusText));
                break;
        }

        using var text = uiText.Enter();
        if (IsWaitingForDuty)
        {
            dtrEntry.Tooltip = new SeString(new TextPayload(uiText.Language == "hi"
                ? "Waiting for duty"
                : UiText.T("Waiting for duty")));
            return;
        }
        var fren = Configuration.KrangleEnabled ? KrangleService.KrangleName(config.FrenName) : config.FrenName;
        // Game-rendered DTR text cannot use the ImGui shaping route.
        if (uiText.Language == "hi")
        {
            dtrEntry.Tooltip = new SeString(new TextPayload(config.Enabled
                ? $"Fren Rider active - Following {fren}. Coppelia: {CoppeliaPowerlevelLeaseService.StatusText}. Cleanup: {ExternalAutomationCleanupService.StatusText}"
                : $"Fren Rider disabled - Click to toggle. Coppelia: {CoppeliaPowerlevelLeaseService.StatusText}. Cleanup: {ExternalAutomationCleanupService.StatusText}"));
            return;
        }
        dtrEntry.Tooltip = new SeString(new TextPayload(config.Enabled
            ? UiText.F("Fren Rider active - Following {0}. Coppelia: {1}. Cleanup: {2}", fren,
                UiText.T(CoppeliaPowerlevelLeaseService.StatusText), UiText.T(ExternalAutomationCleanupService.StatusText))
            : UiText.F("Fren Rider disabled - Click to toggle. Coppelia: {0}. Cleanup: {1}",
                UiText.T(CoppeliaPowerlevelLeaseService.StatusText), UiText.T(ExternalAutomationCleanupService.StatusText))));
    }

    /// <summary>
    /// Debug log that only fires when SpamPrinter is enabled in config.
    /// </summary>
    public void SpamLog(string message)
    {
        var config = ConfigManager.GetActiveConfig();
        if (config.SpamPrinter == 1)
            Log.Debug($"[SPAM] {message}");
    }

    public void ReportToChatAndLog(string message, bool isError = false)
    {
        if (isError)
        {
            ChatGui.PrintError(message);
            Log.Warning(message);
            return;
        }

        ChatGui.Print(message);
        Log.Information(message);
    }

    public void ToggleConfigUi() => ConfigWindow.Toggle();
    public void ToggleMainUi() => MainWindow.Toggle();
    public void ToggleMiniUi() => MagiaMiniWindow.Toggle();
    public void OpenRaidMode()
    {
        RaidModeService.Enable();
        RaidWindow.IsOpen = true;
    }
    internal void ApplyWindowOpacity(MaterialWindowOpacity opacity, string name)
    {
        opacity.Apply(name, Math.Clamp(Configuration.UiWindowOpacityPercent, 10, 100) / 100f, Configuration.UiTransparencyEnabled,
            Configuration.UiAutoFade, Math.Clamp(Configuration.UiFadedOpacityPercent, 10, 100) / 100f,
            float.IsFinite(Configuration.UiUnfocusedDelaySeconds) ? Math.Max(0, Configuration.UiUnfocusedDelaySeconds) : 10);
    }

    internal void DrawWindowAppearance()
    {
        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("Window appearance");
        UiGui.TextDisabled("Global settings");
        var config = Configuration;
        var changed = false;
        var labels = new MaterialAppearanceLabels(UiText.T("Color"), UiText.T("Language"), UiText.T("Teal"),
            UiText.T("Blue"), UiText.T("Pink"), UiText.T("Custom RGB"));
        var paletteWidth = new[] { labels.Color, labels.Teal, labels.Blue, labels.Pink, labels.Custom }
            .Sum(label => MaterialText.Measure(label).X) + 10 * ImGui.GetStyle().FramePadding.X
            + 5 * ImGui.GetStyle().ItemSpacing.X;
        var minimum = Math.Max(paletteWidth, UiGui.SettingsMinimum("Auto-fade when unfocused", "Unfocused opacity (%)"));
        MaterialAppearanceTab.Draw("##WindowAppearanceGroups", new(UiText.T("Theme & Language"), UiText.T("Main window controls"),
            UiText.T("Window opacity"), UiText.T("When unfocused")), minimum, () => UiGui.LcarsPanel("##AppearanceThemeFrame", () =>
        {
            changed |= DrawColourEditor("appearance");
            using (UiGui.SettingRow("Language"))
            {
                UiGui.SettingLabel(); ImGui.SameLine(); DrawLanguageSelector();
            }
            using (UiGui.SettingRow("Compact mode"))
            {
                var compact = config.UiCompact;
                if (UiGui.Checkbox("C", ref compact)) { config.UiCompact = compact; changed = true; }
            }
        }), () => UiGui.LcarsPanel("##AppearanceMainControlsFrame", () =>
        {
            var styling = config.UiStylingEnabled;
            using (UiGui.SettingRow("UI styling"))
                if (UiGui.Checkbox("UI styling###UiStylingEnabled", ref styling))
                { config.UiStylingEnabled = styling; changed = true; }
            var locked = config.UiWindowsLocked;
            using (UiGui.SettingRow("Lock window movement and resizing"))
                if (UiGui.Checkbox("Lock window movement and resizing###UiWindowsLocked", ref locked))
                { config.UiWindowsLocked = locked; changed = true; }
            var showStatus = config.UiShowTitlebarStatus;
            using (UiGui.SettingRow("Show titlebar status"))
                if (UiGui.Checkbox("Show titlebar status###UiShowTitlebarStatus", ref showStatus))
                { config.UiShowTitlebarStatus = showStatus; changed = true; }
            var detailedStatus = config.UiDetailedTitlebarStatus;
            using (UiGui.SettingRow("Detailed titlebar status"))
                if (UiGui.Checkbox("Detailed titlebar status###UiDetailedTitlebarStatus", ref detailedStatus))
                { config.UiDetailedTitlebarStatus = detailedStatus; changed = true; }
            var compactVisible = config.UiCompactVisibleOnMainWindow;
            using (UiGui.SettingRow("Compact visible on main window"))
                if (UiGui.Checkbox("Compact visible on main window###UiCompactVisibleOnMainWindowSettings", ref compactVisible))
                { config.UiCompactVisibleOnMainWindow = compactVisible; changed = true; }
            var transparencyVisible = config.UiTransparencyVisibleOnMainWindow;
            using (UiGui.SettingRow("Transparency visible on main window"))
                if (UiGui.Checkbox("Transparency visible on main window###UiTransparencyVisibleOnMainWindowSettings", ref transparencyVisible))
                { config.UiTransparencyVisibleOnMainWindow = transparencyVisible; changed = true; }
            var languageVisible = config.UiLanguageVisibleOnMainWindow;
            using (UiGui.SettingRow("Language visible on main window"))
                if (UiGui.Checkbox("Language visible on main window###UiLanguageVisibleOnMainWindowSettings", ref languageVisible))
                { config.UiLanguageVisibleOnMainWindow = languageVisible; changed = true; }
        }), () => UiGui.LcarsPanel("##AppearanceOpacityFrame", () =>
        {
            changed |= DrawBackgroundBlurControls("appearance-blur");
            var enabled = config.UiTransparencyEnabled;
            using (UiGui.SettingRow("Transparency"))
                if (UiGui.Checkbox("Transparency###UiTransparencyEnabledSettings", ref enabled))
                { config.UiTransparencyEnabled = enabled; changed = true; }
            ImGui.BeginDisabled(!config.UiTransparencyEnabled);
            try
            {
                var opacity = Math.Clamp(config.UiWindowOpacityPercent, 10, 100);
                using (UiGui.SettingRow("Opacity (%)"))
                {
                    ImGui.SetNextItemWidth(180 * MaterialTheme.Metrics.Scale);
                    if (UiGui.AppearanceSliderInt("Opacity (%)###UiWindowOpacityPercentSettings", ref opacity, 10, 100, "%d%%", ImGuiSliderFlags.AlwaysClamp))
                    { config.UiWindowOpacityPercent = opacity; changed = true; }
                }
            }
            finally { ImGui.EndDisabled(); }
        }), () => UiGui.LcarsPanel("##AppearanceUnfocusedFrame", () =>
        {
            var autoFade = config.UiAutoFade;
            using (UiGui.SettingRow("Auto-fade when unfocused"))
                if (UiGui.Checkbox("Auto-fade when unfocused###UiAutoFadeSettings", ref autoFade))
                { config.UiAutoFade = autoFade; changed = true; }
            ImGui.BeginDisabled(!config.UiTransparencyEnabled);
            try
            {
                var faded = Math.Clamp(config.UiFadedOpacityPercent, 10, 100);
                using (UiGui.SettingRow("Unfocused opacity (%)"))
                {
                    ImGui.SetNextItemWidth(180 * MaterialTheme.Metrics.Scale);
                    if (UiGui.AppearanceSliderInt("Unfocused opacity (%)###UiFadedOpacityPercentSettings", ref faded, 10, 100, "%d%%", ImGuiSliderFlags.AlwaysClamp))
                    { config.UiFadedOpacityPercent = faded; changed = true; }
                }
                ImGui.BeginDisabled(!autoFade);
                try
                {
                    var delay = float.IsFinite(config.UiUnfocusedDelaySeconds) ? Math.Max(0, config.UiUnfocusedDelaySeconds) : 10;
                    using (UiGui.SettingRow("Unfocused delay (seconds)"))
                    {
                        ImGui.SetNextItemWidth(110 * MaterialTheme.Metrics.Scale);
                        if (UiGui.AppearanceInputFloat("Unfocused delay (seconds)###UiUnfocusedDelaySecondsSettings", ref delay))
                        { config.UiUnfocusedDelaySeconds = float.IsFinite(delay) ? Math.Max(0, delay) : 10; changed = true; }
                    }
                }
                finally { ImGui.EndDisabled(); }
            }
            finally { ImGui.EndDisabled(); }
        }));
        if (changed) config.Save();
        UiGui.LcarsPanel("##AppearanceSoundsFrame", DrawLcarsSounds, 1);
    }

    internal void DrawTransparency()
    {
        var enabled = Configuration.UiTransparencyEnabled;
        if (UiGui.Checkbox("Transparency" + "###UiTransparencyHeader", ref enabled))
        { Configuration.UiTransparencyEnabled = enabled; Configuration.Save(); }
    }

}
