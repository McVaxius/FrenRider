using AethertekUI.Dalamud;
using AethertekUI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FrenRider.Models;
using FrenRider.Services;
using Lumina.Excel.Sheets;

namespace FrenRider.Windows;

public partial class ConfigWindow : Window, IDisposable
{
    private readonly AethertekUI.Dalamud.MaterialSupportLog supportLog = new();
    private readonly MaterialWindowMotion motion = new();
    private readonly AethertekUI.MaterialWindowOpacity windowOpacity = new();
    private readonly AethertekUI.Dalamud.MaterialWindowLock movementLock = new();
    private readonly Plugin plugin;
    private readonly Configuration configuration;
    private readonly ConfigManager configManager;

    private string currentTab = "Profile";
    private string currentPage = "Profile";
    private int automationSection;
    private static readonly string[] AutomationSections =
        { "Loot & Equipment", "Food", "Repair", "Desynthesis", "Idle Behavior", "Maintenance", "Debug" };
    private static readonly string[] SettingsPages = { "Profile", "Follow", "Combat", "Limit Break", "Duty / ADS / Exit",
        "Recovery", "Automation", "Chocobo", "Window appearance", "UI / About" };
    private string editingAccountId = "";
    private string editingCharacterKey = "";
    private string editingRemoteRowId = "";
    private string observedActiveAccountId = "";
    private string observedActiveCharacterKey = "";
    private string accountAliasEdit = "";
    private string frenNameInput = "";
    private bool frenNameFocused = false;
    private string mountSearch = "";
    private string foodSearch = "";
    private bool isDraggingSplitter = false;
    private string whitelistInput = "";
    private string clingExclusionSearch = "";
    private uint clingExclusionAreaToAdd;
    private string[]? mountNames;
    private List<(uint Id, string Name)>? foodItems;
    private string companionWindowStatus = "";
    private bool selectChocoboTab;

    private static readonly string[] CompanionStances = { "Free Stance", "Defender Stance", "Attacker Stance", "Healer Stance", "Follow" };
    private static readonly (int ItemId, string Name)[] ChocoboFoods =
    {
        (0, "None"),
        (7894, "Curiel Root"),
        (7895, "Sylkis Bud"),
        (7897, "Mimett Gourd"),
        (7898, "Tantalplant"),
        (7900, "Pahsana Fruit"),
    };
    internal static string ChocoboFoodName(int itemId)
        => ChocoboFoods.FirstOrDefault(food => food.ItemId == itemId).Name ?? "Unsupported companion food";
    internal static string ChocoboFoodTooltip(int itemId)
    {
        var effect = itemId switch
        {
            7894 => "Increases EXP earned by your chocobo companion.",
            7895 => "Increases your chocobo companion's attack potency.",
            7897 => "Increases your chocobo companion's healing magic potency.",
            7898 => "Increases your chocobo companion's maximum HP.",
            7900 => "Increases your chocobo companion's enmity.",
            _ => null,
        };
        return effect == null ? UiText.T(itemId == 0 ? "No companion food selected." : "Unsupported companion food")
            : UiText.T(ChocoboFoodName(itemId)) + "\n" + UiText.T(effect) + "\n\n"
                + UiText.T("Field feeding grants this buff. If this is your chocobo's favorite food, it grants the stronger version. Favorite food is established through stable training.");
    }
    private static readonly string[] ChocoboSkillTrees = { "Defender", "Attacker", "Healer" };
    private static readonly string[] ChocoboSkillPriorityLabels = { "First skill tree", "Second skill tree (optional)", "Third skill tree (optional)" };
    private static readonly string[] ClingTypes = { "NavMesh", "Visland", "BossMod Follow", "Vanilla Follow" };
    private static readonly string[] RotationPlugins = { "BMR", "DAEDALUS", "GodMod / GMC", "RSR", "VBM", "WRATH" };
    // Keep saved plugin IDs stable while displaying names alphabetically.
    private static readonly int[] RotationPluginIds = { 0, 4, 5, 2, 1, 3 };
    private static readonly string[] DaedalusTargetModes = { "None", "Focus", "Split", "Kill Adds" };
    private static readonly string[] RsrOperatingModes = { "Auto", "Manual", "None", "Support" };
    private static readonly string[] RsrAggroTypes =
    {
        "All Attackable Targets",
        "Previously Engaged Targets",
        "All Targets When Solo in Duty",
        "All Targets When Solo",
        "Solo Deep Dungeon Smart",
    };
    private static readonly string[] BossModAIOptions = { "on", "off" };
    private static readonly string[] CleanupModes = { "Restore snapshot", "Turn everything off" };
    private static readonly string[] Positionals = { "Front", "Rear", "Any", "Auto" };
    private static readonly string[] FollowInCombatOptions = { "No", "Yes", "Auto" };
    private static readonly string[] AdsMaturityOptions = { "0 - Not Cleared", "1 - 1P Unsync Cleared", "2 - 1P Duty Support", "3 - 4P Sync Cleared" };
    private static readonly string[] LootTypes = { "unchanged", "need", "greed", "pass" };
    private static readonly string[] OnOff = { "Off", "On" };
    private static readonly string[] IdleActionModes = { "Specific Action", "Action From List" };
    private static readonly string[] IdleListModes = { "Default List", "Custom List" };
    private static readonly string[] ArcanistJobOptions = { "Scholar", "Summoner" };
    private static readonly string[] RepairModes = { "Disabled", "Self", "NPC no-inn", "NPC No Inn + No TP", "NPC repair + inn room" };
    private static readonly string[] RepairCities = { "Automatic", "Ul'dah", "Gridania", "Limsa Lominsa", "Ishgard", "Crystarium", "Old Sharlayan", "Tuliyollal" };

    public ConfigWindow(Plugin plugin) : base("Fren Rider Settings###FrenRiderConfig")
    {
        Flags = ImGuiWindowFlags.None;
        Size = new Vector2(900, 550);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(650, 430),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        this.plugin = plugin;
        this.configuration = plugin.Configuration;
        this.configManager = plugin.ConfigManager;
        editingAccountId = configManager.CurrentAccountId;
        editingCharacterKey = configManager.ActiveCharacterKey;
        observedActiveAccountId = configManager.CurrentAccountId;
        observedActiveCharacterKey = configManager.ActiveCharacterKey;
    }

    public override void OnClose() => ReleaseSelectionLists();

    public void Dispose() => ReleaseSelectionLists();

    internal void ReleaseSelectionLists()
    {
        mountNames = null;
        foodItems = null;
    }

    internal void OpenChocoboTesting()
    {
        selectChocoboTab = true;
        IsOpen = true;
    }

    private static string[] LoadMountNames()
    {
        try
        {
            var names = new List<string> { "Mount Roulette" };
            var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Mount>();
            if (sheet != null)
            {
                foreach (var row in sheet)
                {
                    var name = row.Singular.ToString();
                    if (!string.IsNullOrWhiteSpace(name))
                        names.Add(name);
                }
            }
            names.Sort(1, names.Count - 1, StringComparer.OrdinalIgnoreCase);
            Plugin.Log.Information($"Loaded {names.Count} mount names from game data");
            return names.ToArray();
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"Failed to load mount names: {ex.Message}");
            return ["Mount Roulette", "Company Chocobo"];
        }
    }

    private List<(uint Id, string Name)> GetFoodItems()
    {
        if (foodItems is not null) return foodItems;
        var items = new List<(uint Id, string Name)>();
        foodItems = items;

        try
        {
            var itemSheet = Plugin.DataManager.GetExcelSheet<Item>();
            if (itemSheet == null) return items;

            foreach (var item in itemSheet)
            {
                if (item.RowId == 0) continue;
                if (item.ItemUICategory.RowId != 46) continue;

                var name = item.Name.ToString();
                if (string.IsNullOrWhiteSpace(name)) continue;

                items.Add((item.RowId, name));
            }

            Plugin.Log.Information($"[ConfigWindow] Loaded {items.Count} food items from Lumina");
        }
        catch (Exception ex)
        {
            Plugin.Log.Error($"[ConfigWindow] Failed to load food items: {ex.Message}");
        }
        return items;
    }

    public override void PreDraw()
    {
        if (configManager.GetCurrentAccount(editingAccountId) == null)
        {
            editingAccountId = configManager.GetCurrentAccount()?.AccountId
                ?? (configManager.Accounts.Count == 1 ? configManager.Accounts.Keys.Single() : "");
            editingCharacterKey = editingRemoteRowId = "";
        }
        SyncEditingSelectionWithActiveCharacter();

        if (configuration.IsConfigWindowMovable)
            Flags &= ~ImGuiWindowFlags.NoMove;
        else
            Flags |= ImGuiWindowFlags.NoMove;

        // Update window title based on selected character (krangled if enabled)
        var remote = GetEditingRemoteProfile();
        var sel = editingCharacterKey;
        var displaySel = remote != null
            ? $"REMOTE: {Disp(GetRemoteDisplayLabel(remote))}"
            : string.IsNullOrEmpty(sel) ? "DEFAULT CONFIG" : Disp(sel);
        WindowName = $"Fren Rider Settings - {displaySel}###FrenRiderConfig";
        motion.Prepare(this, reducedMotion: !plugin.Configuration.UiStylingEnabled, roundedCorners: plugin.Configuration.UiStylingEnabled);
        movementLock.Apply(this, plugin.Configuration.UiWindowsLocked);
    }

    public override void PostDraw()
    {
        movementLock.Restore(this);
        motion.Restore(this);
        UiGui.ImageTitleWithStatus(this, UiText.T(WindowName.Split("###", 2)[0]), plugin.OriginalIcon, plugin.TitlebarStatus());
        plugin.DrawAppearanceTitleBarPopups(this, windowOpacity);
        plugin.ApplyWindowOpacity(windowOpacity, WindowName);
    }

    public override void Draw()
    {
        motion.DrawChrome();
        FrenRiderPresentation.DrawBackdrop(windowOpacity.CurrentOpacity);
        using var glassBackgrounds = FrenRiderPresentation.GlassBackgroundStyle();
        if (FrenRiderPresentation.IsLcars)
        {
            using (UiText.Font(UiFontRole.Title)) FrenRiderPresentation.LcarsHeader(UiText.T("Settings"));
        }
        var remote = GetEditingRemoteProfile();

        var selectedLabel = remote is not null ? UiText.F("REMOTE: {0}", Disp(GetRemoteDisplayLabel(remote)))
            : string.IsNullOrEmpty(editingCharacterKey) ? UiText.T("DEFAULT CONFIG") : Disp(editingCharacterKey);
        var account = configManager.GetCurrentAccount(editingAccountId);
        var scopeLabel = (account is null ? UiText.T("ACCOUNT") : Disp(account.AccountAlias)) + "  /  " + selectedLabel;
        if (UiGui.Button("##FrenRiderProfileScope", display: scopeLabel)) ImGui.OpenPopup("##FrenRiderProfileScopePopup");
        var actionsWidth = MaterialText.Measure(UiText.T("Profile actions")).X + ImGui.GetStyle().FramePadding.X * 2;
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + actionsWidth
            <= ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X) ImGui.SameLine();
        ImGui.BeginDisabled(account is null);
        if (UiGui.Button("Profile actions")) ImGui.OpenPopup("##FrenRiderProfileActions");
        ImGui.EndDisabled();
        ImGui.Separator();
        var footerHeight = ImGui.GetTextLineHeight() + ImGui.GetStyle().ItemSpacing.Y * 3 + 1;
        var bodyHeight = Math.Max(ImGui.GetFrameHeight(), ImGui.GetContentRegionAvail().Y - footerHeight);
        if (selectChocoboTab)
        {
            currentPage = currentTab = "Chocobo";
            selectChocoboTab = false;
        }
        var panelWidth = Math.Clamp(configuration.LeftPanelWidth, UiHelpers.Scale(120), Math.Max(UiHelpers.Scale(120), ImGui.GetContentRegionAvail().X * .45f));

        // Retain the original child roots for moved profile fields and page controls.
        using var childStyle = new MaterialStyleScope();
        if (FrenRiderPresentation.Style == FrenRiderUiStyle.Glassmorphism
            || FrenRiderPresentation.BackgroundBlurEnabled(configuration))
            childStyle.Color(ImGuiCol.ChildBg, Vector4.Zero);
        uint profileRoot;
        var navigationVisible = ImGui.BeginChild("LeftPanel", new Vector2(panelWidth, bodyHeight), false);
        try
        {
            profileRoot = ImGui.GetID("");
            if (navigationVisible) DrawSettingsNavigation();
        }
        finally { ImGui.EndChild(); }

        ImGui.SameLine();

        // Splitter handle (vertical drag bar)
        var cursorPos = ImGui.GetCursorScreenPos();
        var splitterHeight = bodyHeight;
        ImGui.InvisibleButton("##Splitter", new Vector2(UiHelpers.Scale(6), splitterHeight));
        if (ImGui.IsItemActive())
        {
            var delta = ImGui.GetIO().MouseDelta.X;
            if (delta != 0)
            {
                configuration.LeftPanelWidth = Math.Clamp(panelWidth + delta, 120f, 500f);
                if (!isDraggingSplitter)
                    isDraggingSplitter = true;
            }
        }
        else if (isDraggingSplitter)
        {
            isDraggingSplitter = false;
            configuration.Save();
        }
        if (ImGui.IsItemHovered() || ImGui.IsItemActive())
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);

        // Draw visible splitter line
        var drawList = ImGui.GetWindowDrawList();
        var lineColor = ImGui.IsItemHovered() || ImGui.IsItemActive()
            ? ImGui.GetColorU32(AethertekUI.MaterialTheme.Current.Colors.Primary)
            : ImGui.GetColorU32(AethertekUI.MaterialTheme.Current.Colors.OutlineVariant);
        drawList.AddLine(new Vector2(cursorPos.X + UiHelpers.Scale(2), cursorPos.Y), new Vector2(cursorPos.X + UiHelpers.Scale(2), cursorPos.Y + splitterHeight), lineColor, UiHelpers.Scale(2));

        ImGui.SameLine();

        uint pageRoot;
        var pageVisible = ImGui.BeginChild("RightPanel", new Vector2(0, bodyHeight), false);
        try
        {
            pageRoot = ImGui.GetID("");
            remote = GetEditingRemoteProfile();
            if (pageVisible)
            {
                if (configManager.GetCurrentAccount(editingAccountId) is not null)
                    DrawRightPanel(GetEditingConfig(), remote);
                else
                    UiGui.TextWrapped("Log in to a character to create one.");
            }
        }
        finally { ImGui.EndChild(); }

        ImGui.Separator();
        MaterialText.TextDisabled(UiText.F("Editing: {0}", selectedLabel));

        var popupWidth = Math.Max(UiHelpers.Scale(320), MaterialText.Measure(scopeLabel).X + ImGui.GetStyle().WindowPadding.X * 2);
        ImGui.SetNextWindowSizeConstraints(new Vector2(Math.Min(popupWidth, ImGui.GetMainViewport().WorkSize.X * .8f), 0),
            new Vector2(ImGui.GetMainViewport().WorkSize.X * .8f, ImGui.GetMainViewport().WorkSize.Y * .8f));
        if (ImGui.BeginPopup("##FrenRiderProfileScopePopup"))
        {
            try
            {
                ImGuiP.PushOverrideID(profileRoot);
                try { DrawLeftPanel(); }
                finally { ImGui.PopID(); }
            }
            finally { ImGui.EndPopup(); }
        }
        ImGui.SetNextWindowSize(new Vector2(Math.Min(UiHelpers.Scale(380),
            Math.Max(1, ImGui.GetMainViewport().WorkSize.X - ImGui.GetStyle().WindowPadding.X * 2)), 0), ImGuiCond.Always);
        if (ImGui.BeginPopup("##FrenRiderProfileActions"))
        {
            try
            {
                if (configManager.GetCurrentAccount(editingAccountId) is not null)
                {
                    ImGuiP.PushOverrideID(pageRoot);
                    try { DrawProfileActions(GetEditingRemoteProfile()); }
                    finally { ImGui.PopID(); }
                }
            }
            finally { ImGui.EndPopup(); }
        }
    }

    private void DrawSettingsNavigation()
    {
        using var style = new MaterialStyleScope();
        style.Style(ImGuiStyleVar.ItemSpacing, UiHelpers.Scale(new Vector2(4, configuration.UiCompact ? 3 : 5)));
        if (FrenRiderPresentation.IsLcars)
        {
            style.Color(ImGuiCol.Header, FrenRiderPresentation.LcarsBar(1));
            style.Color(ImGuiCol.HeaderHovered, FrenRiderPresentation.LcarsBar(1));
            style.Color(ImGuiCol.HeaderActive, FrenRiderPresentation.LcarsBar(1));
        }
        else if (FrenRiderPresentation.Decorated)
        {
            style.Color(ImGuiCol.Header, MaterialTheme.Current.Colors.SecondaryContainer);
            style.Color(ImGuiCol.HeaderHovered, MaterialTheme.Current.Colors.SecondaryContainer);
            style.Color(ImGuiCol.HeaderActive, MaterialTheme.Current.Colors.SecondaryContainer);
        }
        foreach (var page in SettingsPages)
        {
            var caption = UiText.T(page);
            var width = Math.Max(1, ImGui.GetContentRegionAvail().X);
            var inset = UiHelpers.Scale(new Vector2(8, configuration.UiCompact ? 5 : 7));
            var measured = MaterialText.Measure(caption, false, Math.Max(1, width - inset.X * 2));
            var origin = ImGui.GetCursorScreenPos();
            var selected = currentPage == page;
            var clicked = ImGui.Selectable("##Page" + page, selected, ImGuiSelectableFlags.None,
                new Vector2(width, Math.Max(ImGui.GetTextLineHeight(), measured.Y) + inset.Y * 2));
            MaterialText.AddText(ImGui.GetWindowDrawList(), ImGui.GetFont(), ImGui.GetFontSize(), origin + inset,
                MaterialCanvas.Color(FrenRiderPresentation.IsLcars && (selected || ImGui.IsItemHovered() || ImGui.IsItemActive())
                    ? FrenRiderPresentation.ReadableInk(FrenRiderPresentation.LcarsBar(1))
                    : selected || FrenRiderPresentation.Decorated && (ImGui.IsItemHovered() || ImGui.IsItemActive())
                        ? MaterialTheme.Current.Colors.OnSecondaryContainer : MaterialTheme.Current.Colors.OnSurface),
                caption, Math.Max(1, width - inset.X * 2));
            if (clicked)
            {
                currentPage = page;
                currentTab = page == "Duty / ADS / Exit" ? "Duty" : page is "Window appearance" or "UI / About" ? "UI" : page;
            }
        }
    }

    private void DrawLeftPanel()
    {
        var account = configManager.GetCurrentAccount(editingAccountId);
        if (configManager.Accounts.Count > 0 && UiGui.BeginCombo("##EditingAccount",
                account is null ? UiText.T("ACCOUNT") : Disp(account.AccountAlias), literalPreview: true))
        {
            foreach (var saved in configManager.Accounts.Values.OrderBy(a => a.AccountAlias, StringComparer.OrdinalIgnoreCase))
            {
                ImGui.PushID(saved.AccountId);
                if (UiGui.Selectable("##Account", saved.AccountId == editingAccountId, Disp(saved.AccountAlias)))
                {
                    editingAccountId = saved.AccountId;
                    editingCharacterKey = editingRemoteRowId = "";
                    SyncFrenNameInput();
                }
                ImGui.PopID();
            }
            UiGui.EndCombo();
            account = configManager.GetCurrentAccount(editingAccountId);
        }
        if (account == null)
        {
            UiGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "No account loaded.");
            UiGui.TextWrapped("Log in to a character to create one.");
            return;
        }

        // Account alias (editable)
        UiGui.TextColored(AethertekUI.MaterialTheme.Current.Colors.Secondary, "ACCOUNT");
        if (accountAliasEdit != account.AccountAlias)
            accountAliasEdit = account.AccountAlias;

        if (configuration.KrangleEnabled)
        {
            var krangledAlias = Disp(accountAliasEdit);
            ImGui.SetNextItemWidth(-1);
            UiGui.InputText("##AccountAliasKrangled", ref krangledAlias, 64, ImGuiInputTextFlags.ReadOnly);
            if (ImGui.IsItemHovered())
                UiGui.SetTooltip("Disable Krangle to edit the account alias.");
        }
        else
        {
            ImGui.SetNextItemWidth(-1);
            if (UiGui.InputText("##AccountAlias", ref accountAliasEdit, 64))
            {
                configManager.UpdateAccountAlias(accountAliasEdit, editingAccountId);
            }
        }
        HelpMarker("Human-readable alias for this account group. Linked to account ID internally.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // DEFAULT CONFIG
        var isDefault = string.IsNullOrEmpty(editingRemoteRowId) && string.IsNullOrEmpty(editingCharacterKey);
        if (UiGui.Selectable("DEFAULT CONFIG", isDefault))
        {
            editingCharacterKey = "";
            editingRemoteRowId = "";
            SyncFrenNameInput();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // Current character (green highlight, with spacing)
        var currentCharKey = GetCurrentCharacterKey();
        if (!string.IsNullOrEmpty(currentCharKey))
        {
            var isCurrent = string.IsNullOrEmpty(editingRemoteRowId) && editingCharacterKey == currentCharKey;
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.4f, 1f, 0.4f, 1));
            if (UiGui.Selectable(currentCharKey, isCurrent, Disp(currentCharKey)))
            {
                editingCharacterKey = currentCharKey;
                editingRemoteRowId = "";
                SyncFrenNameInput();
            }
            ImGui.PopStyleColor();
            ImGui.Spacing();
        }

        // Other characters sorted alphabetically (with spacing between)
        foreach (var charKey in configManager.GetSortedCharacterKeys(editingAccountId))
        {
            if (charKey == currentCharKey) continue;
            var isSelected = string.IsNullOrEmpty(editingRemoteRowId) && editingCharacterKey == charKey;
            if (UiGui.Selectable(charKey, isSelected, Disp(charKey)))
            {
                editingCharacterKey = charKey;
                editingRemoteRowId = "";
                SyncFrenNameInput();
            }
            ImGui.Spacing();
        }

        var remoteProfiles = configManager.GetSortedRemoteProfiles(editingAccountId).ToList();
        if (remoteProfiles.Count == 0)
            return;

        ImGui.Separator();
        ImGui.Spacing();
        UiGui.TextColored(new Vector4(0.85f, 0.5f, 1f, 1f), "REMOTE PROFILES (DAD)");
        UiGui.TextWrapped("Separate profiles for exact remote identities. They never become local character rows.");
        ImGui.Spacing();
        foreach (var remote in remoteProfiles)
        {
            var selected = string.Equals(editingRemoteRowId, remote.RowId, StringComparison.Ordinal);
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.9f, 0.65f, 1f, 1f));
            if (UiGui.Selectable($"REMOTE: {GetRemoteDisplayLabel(remote)}##Remote{remote.RowId}", selected, UiText.F("REMOTE: {0}", Disp(GetRemoteDisplayLabel(remote)))))
            {
                editingRemoteRowId = remote.RowId;
                SyncFrenNameInput();
            }
            ImGui.PopStyleColor();
            ImGui.Spacing();
        }
    }

    private void DrawProfileActions(RemoteProfileRow? remote)
    {
        var isDefaultConfig = IsDefaultConfigSelected();
        var krangleEnabled = configuration.KrangleEnabled;
        if (UiGui.Checkbox("Krangle", ref krangleEnabled))
        {
            configuration.KrangleEnabled = krangleEnabled;
            configuration.Save();
            KrangleService.ClearCache();
        }
        HelpMarker("Garble all identifying text (character names, fren names, servers)\nwith military/exercise words. Useful for taking screenshots\nto report issues without revealing personal info.");

        // Measure the complete translated action group before right-aligning it.
        float ActionWidth(string label, bool help = false)
        {
            var helpGap = ImGui.GetStyle().ItemSpacing.X;
            using var controls = MaterialControls.Push(MaterialControlContext.Toolbar);
            return MaterialText.Measure(UiText.T(label)).X + 2 * ImGui.GetStyle().FramePadding.X
                + (help ? helpGap + MaterialText.Measure(UiText.T("(?)")).X : 0);
        }
        float ToolbarRight() => Math.Min(ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X,
            ImGuiP.GetCurrentWindow().InnerClipRect.Max.X);
        void ContinueAction(string label, bool help = false)
        {
            if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + ActionWidth(label, help)
                <= ToolbarRight()) ImGui.SameLine();
        }
        var actionWidths = remote != null ? new[] { ActionWidth("DELETE REMOTE") }
            : isDefaultConfig ? new[] { ActionWidth("Everything Sync"), ActionWidth("Full Tab Sync"), ActionWidth("Reset All", true), ActionWidth("Reset This", true) }
            : new[] { ActionWidth("Reset All", true), ActionWidth("Reset This", true), ActionWidth("DELETE") };
        var buttonGroupWidth = actionWidths.Sum() + (actionWidths.Length - 1) * ImGui.GetStyle().ItemSpacing.X;
        var right = ToolbarRight();
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + buttonGroupWidth <= right)
            ImGui.SameLine(right - ImGui.GetWindowPos().X + ImGui.GetScrollX() - buttonGroupWidth);

        if (remote != null)
        {
            var ctrlHeld = ImGui.GetIO().KeyCtrl;
            if (!ctrlHeld) ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.5f);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.7f, 0.1f, 0.1f, 1));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.9f, 0.2f, 0.2f, 1));
            if (UiGui.Button("DELETE REMOTE") && ctrlHeld && configManager.DeleteRemoteProfile(remote.RowId, editingAccountId))
            {
                editingRemoteRowId = "";
                SyncFrenNameInput();
            }
            ImGui.PopStyleColor(2);
            if (!ctrlHeld) ImGui.PopStyleVar();
            if (ImGui.IsItemHovered())
                UiGui.SetTooltip("Hold CTRL and click to delete this remote profile.");
        }
        else if (isDefaultConfig)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.45f, 0.7f, 1));
            if (UiGui.Button("Everything Sync"))
                ReportDefaultSync("all settings", configManager.ApplyDefaultToAllCharacters(editingAccountId));
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                UiGui.SetTooltip("Copy DEFAULT CONFIG character-profile settings to every character profile in this account.");

            ContinueAction("Full Tab Sync");
            var canSyncCurrentTab = ConfigManager.CanSyncDefaultTab(currentTab);
            if (!canSyncCurrentTab)
                ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.5f);

            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.2f, 0.5f, 0.35f, 1));
            if (UiGui.Button("Full Tab Sync") && canSyncCurrentTab)
                ReportDefaultSync($"{GetCurrentTabDisplayName()} tab", configManager.ApplyDefaultTabToAllCharacters(currentTab, editingAccountId));
            ImGui.PopStyleColor();

            if (!canSyncCurrentTab)
                ImGui.PopStyleVar();

            if (ImGui.IsItemHovered())
                UiGui.SetTooltip(canSyncCurrentTab
                    ? "Copy this DEFAULT CONFIG tab to every character profile in this account."
                    : "UI / About uses global settings and is not copied to character profiles.");

            ContinueAction("Reset All", true);
        }

        if (remote == null)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.6f, 0.2f, 0.2f, 1));
            if (UiGui.Button("Reset All"))
            {
                configManager.ResetCharacterToDefault(editingCharacterKey, editingAccountId);
                SyncFrenNameInput();
            }
            ImGui.PopStyleColor();
            HelpMarker("Reset ALL tabs for this character to default values.\nIf editing DEFAULT CONFIG, resets to plugin defaults.");

            ContinueAction("Reset This", true);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.6f, 0.4f, 0.2f, 1));
            if (UiGui.Button("Reset This"))
            {
                configManager.ResetCharacterTabToDefault(editingCharacterKey, currentTab, editingAccountId);
                SyncFrenNameInput();
            }
            ImGui.PopStyleColor();
            HelpMarker("Reset only the current tab for this character to default values.");
        }

        // DELETE button (only for non-default characters, requires CTRL)
        if (remote == null && !string.IsNullOrEmpty(editingCharacterKey))
        {
            ContinueAction("DELETE");
            var io = ImGui.GetIO();
            var ctrlHeld = io.KeyCtrl;
            var isActiveProfile = editingAccountId == configManager.CurrentAccountId
                && string.Equals(editingCharacterKey, configManager.ActiveCharacterKey, StringComparison.Ordinal);
            var canDelete = ctrlHeld && !isActiveProfile;
            if (!canDelete) ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.5f);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.7f, 0.1f, 0.1f, 1));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.9f, 0.2f, 0.2f, 1));
            if (UiGui.Button("DELETE") && canDelete && configManager.DeleteCharacter(editingCharacterKey, editingAccountId))
            {
                editingCharacterKey = GetCurrentCharacterKey();
                SyncFrenNameInput();
            }
            ImGui.PopStyleColor(2);
            if (!canDelete) ImGui.PopStyleVar();
            if (ImGui.IsItemHovered())
                UiGui.SetTooltip(isActiveProfile
                    ? "The currently active character profile cannot be deleted while logged in."
                    : "Hold CTRL and click to delete this character's config.\nThis cannot be undone.");
        }

    }

    private void DrawRightPanel(CharacterConfig config, RemoteProfileRow? remote)
    {
        UiGui.ResetSettingsAlignment();
        UiGui.SettingsDefaultProfile = IsDefaultConfigSelected();
        if (remote != null) DrawRemoteProfileBanner(remote);
        // Match the native BeginTabBar / BeginTabItem seeds used before the sidebar.
        ImGui.PushID("FrenRiderTabs");
        ImGui.PushID(currentPage == "Window appearance" ? "UI / About" : currentPage);
        try
        {
            switch (currentPage)
            {
                case "Profile": DrawPartyTab(config); break;
                case "Follow": DrawDistanceTab(config); break;
                case "Combat": DrawCombatTab(config); break;
                case "Limit Break": DrawLimitBreakTab(config); break;
                case "Duty / ADS / Exit": DrawDutyAdsExitTab(config); break;
                case "Recovery": DrawRecoveryTab(config); break;
                case "Automation": DrawAutomationTab(config); break;
                case "Chocobo": DrawChocoboTab(config); break;
                case "Window appearance": plugin.DrawWindowAppearance(); break;
                case "UI / About": DrawUiAboutTab(); break;
            }
        }
        finally { ImGui.PopID(); ImGui.PopID(); }
    }

    private void DrawPartyTab(CharacterConfig config)
    {
        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("Profile");
        MaterialSettings.Columns("##ProfileGroups", UiGui.SettingsMinimum("DAD Profile Acceptance", "Mount-up to chase fren if >"), () =>
        {
            UiGui.LcarsPanel("##ProfileSection0", () =>
            {
                UiGui.SettingsSection("Fren & Profile", "Fren Name", "DAD Profile Acceptance");
                if (IsDefaultConfigSelected())
                {
                    var enabledByDefault = config.Enabled;
                    using (UiGui.SettingRow("Fren Rider enabled by default"))
                    {
                        if (UiGui.Checkbox("Fren Rider enabled by default", ref enabledByDefault))
                        {
                            config.Enabled = enabledByDefault;
                            SaveEditingAccount();
                        }
                        HelpMarker("New character profiles inherit this setting. Existing characters change only when you use a sync action.");
                        DrawDefaultSettingSyncButton("Fren Rider enabled by default");
                    }
                    DrawAllFrenRiderButton(false);
                    DrawAllFrenRiderButton(true);
                    ImGui.Spacing();
                }

                using (UiText.Font(UiFontRole.BodyStrong)) UiGui.Text("Activation mode");
                if (UiGui.ActivationModeControls(config)) SaveEditingAccount();
                DrawDefaultSettingSyncButton("Activation mode", inline: false);
                UiGui.TextWrapped("New profiles inherit this mode. Sync updates existing profiles.");
                UiGui.TextWrapped("Existing configurations default to Always on.");

                // Fren Name with party dropdown and capitalization fix
                using (UiGui.SettingRow("Fren Name"))
                {

                    if (configuration.KrangleEnabled)
                    {
                        // Krangled: show read-only garbled name
                        var krangled = Disp(config.FrenName);
                        ImGui.SetNextItemWidth(300);
                        UiGui.InputText("##FrenNameKrangled", ref krangled, 64, ImGuiInputTextFlags.ReadOnly);
                        if (ImGui.IsItemHovered())
                            UiGui.SetTooltip("Disable Krangle to edit fren name.");
                    }
                    else
                    {
                        if (frenNameInput != config.FrenName && !frenNameFocused)
                            frenNameInput = config.FrenName;
                        ImGui.SetNextItemWidth(300);
                        UiGui.SettingFieldWidth(ImGui.GetContentRegionAvail().X - MaterialText.Measure(UiText.T("DAD Profile Acceptance")).X - ImGui.GetFrameHeight() - MaterialText.Measure(UiText.T("WL+")).X - MaterialText.Measure("(?)").X - 2 * ImGui.GetStyle().FramePadding.X - 5 * ImGui.GetStyle().ItemSpacing.X);
                        UiGui.InputText("##FrenName", ref frenNameInput, 64);
                        frenNameFocused = ImGui.IsItemActive();
                        if (ImGui.IsItemDeactivatedAfterEdit())
                        {
                            config.FrenName = ConfigManager.FixNameCapitalization(frenNameInput);
                            frenNameInput = config.FrenName;
                            SaveEditingAccount();
                        }

                        // Party member quick-select dropdown
                        ImGui.SameLine();
                        UiGui.SettingFieldWidth(ImGui.GetFrameHeight());
                        if (UiGui.BeginCombo("##PartySelect", "", ImGuiComboFlags.NoPreview | ImGuiComboFlags.PopupAlignLeft))
                        {
                            var partyCount = Plugin.PartyList.Length;
                            if (partyCount > 0)
                            {
                                for (var i = 0; i < partyCount; i++)
                                {
                                    var member = Plugin.PartyList[i];
                                    if (member == null) continue;
                                    var memberName = member.Name.ToString();
                                    var worldName = member.World.Value.Name.ToString();
                                    var display = $"{memberName}@{worldName}";
                                    if (UiGui.Selectable(display))
                                    {
                                        config.FrenName = display;
                                        frenNameInput = display;
                                        SaveEditingAccount();
                                    }
                                }
                            }
                            else
                            {
                                UiGui.TextDisabled("Not in a party");
                            }
                            UiGui.EndCombo();
                        }
                        if (ImGui.IsItemHovered())
                            UiGui.SetTooltip("Select from current party members");

                        // Add to Whitelist button
                        ImGui.SameLine();
                        var currentFren = config.FrenName;
                        var frenBase = currentFren.Split('@')[0].Trim();
                        var canAddWl = !string.IsNullOrEmpty(frenBase) && !config.InviteWhitelist.Contains(frenBase);
                        if (!canAddWl) ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.5f);
                        if (UiGui.SmallButton("WL+"))
                        {
                            if (canAddWl)
                            {
                                config.InviteWhitelist.Add(ConfigManager.FixNameCapitalization(frenBase));
                                SaveEditingAccount();
                            }
                        }
                        if (!canAddWl) ImGui.PopStyleVar();
                        if (ImGui.IsItemHovered())
                            UiGui.SetTooltip(canAddWl
                                ? $"Add '{frenBase}' to Invite Whitelist"
                                : string.IsNullOrEmpty(frenBase) ? "No fren name set" : $"'{frenBase}' already in whitelist");
                    }
                    HelpMarker("Name of the party member to follow. Can be partial if unique.\nThe @Server part is cosmetic for display; targeting uses the name before @.\nNames are auto-capitalized. Select from party or type manually.");
                    DrawDefaultSettingSyncButton("Fren Name");
                }


                if (GetEditingRemoteProfile() == null)
                {
                    using (UiGui.SettingRow("DAD Profile Acceptance"))
                    {

                        var acceptance = (int)config.ProfileAcceptancePolicy;
                        ImGui.SetNextItemWidth(220f);
                        if (UiGui.Combo("##DadProfileAcceptance", ref acceptance, "Temporary\0Off\0Permanent\0"))
                        {
                            config.ProfileAcceptancePolicy = (FrenRiderProfileAcceptancePolicy)acceptance;
                            SaveEditingAccount();
                        }
                        HelpMarker("Temporary uses an in-memory profile only for the exact DAD proposal. Off opts this local character out. Permanent replaces this local character's profile while keeping this choice.");
                        DrawDefaultSettingSyncButton("DAD Profile Acceptance");

                    }
                    if (config.ProfileAcceptancePolicy == FrenRiderProfileAcceptancePolicy.Permanent)
                        UiGui.TextColored(new Vector4(1f, 0.72f, 0.2f, 1f), "Incoming DAD profiles will replace this character's saved profile.");

                    ImGui.Spacing();
                }
            }, 0);
            UiGui.LcarsPanel("##ProfileSection1", () =>
            {
                UiGui.SettingsSection("Travel");
                var teleportDelay = config.TeleportToFrenDelaySeconds;
                var clampedTeleportDelay = Math.Clamp(teleportDelay, 5, 300);
                if (teleportDelay != clampedTeleportDelay)
                {
                    teleportDelay = clampedTeleportDelay;
                    config.TeleportToFrenDelaySeconds = clampedTeleportDelay;
                    SaveEditingAccount();
                }


                var tryTeleport = config.TryTeleportToFrenWhenOutOfZone;
                using (UiGui.SettingRow("Try Teleport to Fren When Out of Zone"))
                {
                    if (UiGui.Checkbox("Try Teleport to Fren When Out of Zone", ref tryTeleport))
                    {
                        config.TryTeleportToFrenWhenOutOfZone = tryTeleport;
                        SaveEditingAccount();
                    }
                    HelpMarker("When enabled, FrenRider waits after your configured fren is still in party but no longer visible, then asks Lifestream to teleport to a random unlocked aetheryte in that zone.");

                    ImGui.SameLine(); UiGui.TextDisabled("after");
                    ImGui.SetNextItemWidth(120);
                    if (UiGui.InputInt("Teleport Delay (seconds)", ref teleportDelay))
                    {
                        config.TeleportToFrenDelaySeconds = Math.Clamp(teleportDelay, 5, 300);
                        SaveEditingAccount();
                    }
                    ImGui.SameLine(); UiGui.TextDisabled("s");
                    HelpMarker("Delay before opening the party window and teleporting. Allowed range: 5-300 seconds. Default: 30.");

                    DrawDefaultSettingSyncButton("Teleport Delay");

                    DrawDefaultSettingSyncButton("Try Teleport to Fren When Out of Zone");
                }

                if (tryTeleport)
                {
                    var followLocalNetworks = config.FollowLocalAetheryteNetworks;
                    using (UiGui.SettingRow("Follow local aetheryte networks"))
                    {
                        if (UiGui.Checkbox("Follow local aetheryte networks", ref followLocalNetworks))
                        {
                            config.FollowLocalAetheryteNetworks = followLocalNetworks;
                            SaveEditingAccount();
                        }
                        HelpMarker("Immediately follow a fren's aethernet jump through Lifestream when you are at the same origin. Supports connected city, residential, and custom networks, including Bozja and Eureka.");
                        DrawDefaultSettingSyncButton("Follow local aetheryte networks");
                    }
                }

                var nudgeInDutyWithoutFren = config.NudgeInDutyWhenFrenNotNearbyOrInZone;
                using (UiGui.SettingRow("Nudge in duty when fren not nearby/in-zone"))
                {
                    if (UiGui.Checkbox("Nudge in duty when fren not nearby/in-zone", ref nudgeInDutyWithoutFren))
                    {
                        config.NudgeInDutyWhenFrenNotNearbyOrInZone = nudgeInDutyWithoutFren;
                        SaveEditingAccount();
                    }
                    HelpMarker("When enabled, FrenRider may issue the fallback forward nudge inside duties even if the configured fren is not visible in your party/object table. Leave disabled for safer duty movement.");
                    DrawDefaultSettingSyncButton("Nudge in duty when fren not nearby/in-zone");
                }
            }, 1);
            UiGui.LcarsPanel("##ProfileSection2", () =>
            {
                UiGui.SettingsSection("Mounting", "Mount Name");
                // Fly You Fools
                var flyYouFools = config.FlyYouFools;
                using (UiGui.SettingRow("Fly You Fools (fly alongside instead of pillion)"))
                {
                    if (UiGui.Checkbox("Fly You Fools (fly alongside instead of pillion)", ref flyYouFools))
                    {
                        config.FlyYouFools = flyYouFools;
                        SaveEditingAccount();
                    }
                    HelpMarker("If enabled, you will summon your own mount instead of pillion riding.\nUseful for flying zones.\n\n⚠ IMPORTANT: This feature requires you to be grouped with your fren.\nIt will not work properly if ungrouped (won't jump into air to follow).");

                    DrawDefaultSettingSyncButton("Fly You Fools");
                }

                var mountUpToChaseFren = config.MountUpToChaseFren;
                using (UiGui.SettingRow("Mount-up to chase fren if >"))
                {
                    if (UiGui.Checkbox("Mount-up to chase fren if >", ref mountUpToChaseFren))
                    {
                        config.MountUpToChaseFren = mountUpToChaseFren;
                        SaveEditingAccount();
                    }


                    var chaseDistance = float.IsFinite(config.MountUpToChaseFrenDistance)
                        ? Math.Max(1f, config.MountUpToChaseFrenDistance)
                        : 1f;
                    if (chaseDistance != config.MountUpToChaseFrenDistance)
                    {
                        config.MountUpToChaseFrenDistance = chaseDistance;
                        SaveEditingAccount();
                    }

                    ImGui.SetNextItemWidth(100);
                    if (UiGui.InputFloat("y from fren##MountUpToChaseFrenDistance", ref chaseDistance))
                    {
                        config.MountUpToChaseFrenDistance = float.IsFinite(chaseDistance)
                            ? Math.Max(1f, chaseDistance)
                            : 1f;
                        SaveEditingAccount();
                    }


                    ImGui.SameLine(); UiGui.TextDisabled("y");
                    var chaseDelay = Math.Clamp(config.MountUpToChaseFrenDelaySeconds, 0, 300);
                    if (chaseDelay != config.MountUpToChaseFrenDelaySeconds)
                    {
                        config.MountUpToChaseFrenDelaySeconds = chaseDelay;
                        SaveEditingAccount();
                    }

                    ImGui.SetNextItemWidth(100);
                    if (UiGui.InputInt("seconds##MountUpToChaseFrenDelaySeconds", ref chaseDelay))
                    {
                        config.MountUpToChaseFrenDelaySeconds = Math.Clamp(chaseDelay, 0, 300);
                        SaveEditingAccount();
                    }
                    ImGui.SameLine(); UiGui.TextDisabled("s");
                    HelpMarker("Outside duties, summon your configured own mount and fly toward a visible fren after horizontal XZ distance exceeds this threshold continuously for the configured delay. Existing zone-specific Max Follow Distance still applies. Distance minimum: 1y. Delay range: 0-300 seconds; 0 means immediate. Defaults: 100y and 30 seconds.");
                    DrawDefaultSettingSyncButton("Mount-up to chase fren");
                }

                // Mount Name (searchable dropdown from game data)
                using (UiGui.SettingRow("Mount Name (if flying solo)"))
                {


                    var currentMount = config.FoolFlier;
                    ImGui.SetNextItemWidth(300);
                    if (UiGui.BeginCombo("##MountSelect", string.IsNullOrEmpty(currentMount) ? "(none)" : currentMount))
                    {
                        var names = mountNames ??= LoadMountNames();
                        // Search field - fixed at top
                        ImGui.SetNextItemWidth(-1);
                        UiGui.InputText("##MountSearch", ref mountSearch, 64);
                        ImGui.Separator();

                        // Scrollable list area
                        ImGui.BeginChild("##MountList", new Vector2(0, 200), false);
                        for (var i = 0; i < names.Length; i++)
                        {
                            if (!string.IsNullOrEmpty(mountSearch) &&
                                !names[i].Contains(mountSearch, StringComparison.OrdinalIgnoreCase))
                                continue;

                            var isSelected = names[i] == currentMount;
                            if (UiGui.Selectable(names[i], isSelected))
                            {
                                config.FoolFlier = names[i];
                                SaveEditingAccount();
                                mountSearch = "";
                            }
                            if (isSelected) ImGui.SetItemDefaultFocus();
                        }
                        ImGui.EndChild();
                        UiGui.EndCombo();
                    }
                    HelpMarker("Select the mount to use when flying solo.\n'Mount Roulette' picks a random mount.\nType to search the list.");
                    DrawDefaultSettingSyncButton("Mount Name");
                }
            }, 2);
        }, () =>
        {
            UiGui.LcarsPanel("##ProfileSection3", () =>
            {
                UiGui.SettingsSection("Maintenance", "Update Interval");
                // Auto Discard
                var autoDiscard = config.EnableAutoDiscard;
                using (UiGui.SettingRow("Auto Discard (/ays discard)"))
                {
                    if (UiGui.Checkbox("Auto Discard (/ays discard)", ref autoDiscard))
                    {
                        config.EnableAutoDiscard = autoDiscard;
                        SaveEditingAccount();
                    }
                    HelpMarker("Runs /ays discard every 10s only while mounted and in a safe idle window.\nFrenRider defers discard during combat, cutscenes, and area transitions.\nRequires AutoRetainer plugin.");
                    DrawDefaultSettingSyncButton("Auto Discard");
                }


                // Update Interval
                var updateInterval = config.UpdateInterval;
                using (UiGui.SettingRow("Update Interval (seconds)"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.InputFloat("Update Interval (seconds)", ref updateInterval, 0.01f, 0.1f, "%.3f"))
                    {
                        config.UpdateInterval = Math.Max(0.05f, updateInterval);
                        SaveEditingAccount();
                    }
                    HelpMarker("How often the plugin runs its main logic loop.\nLower values = more responsive but higher CPU usage.\nDefault: 0.3s. WARNING: Values below 0.1 may impact performance.");
                    DrawDefaultSettingSyncButton("Update Interval");
                }
                if (updateInterval < 0.1f)
                {
                    UiGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "WARNING: Very low update interval may impact game performance!");
                }
            }, 0);
        });
    }

    private void DrawRecoveryTab(CharacterConfig config)
    {
        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("Recovery");
        MaterialSettings.Columns("##RecoveryGroups", Math.Max(420 * MaterialTheme.Metrics.Scale,
            UiGui.SettingsMinimum("Use Phoenix Downs for recovery", "Give up immediately when")), () =>
        {
            UiGui.LcarsPanel("##RecoverySection0", () =>
            {
                UiGui.SettingsSection("Phoenix Down");
                var phoenixRecovery = config.UsePhoenixDownsForRecovery;
                using (UiGui.SettingRow("Use Phoenix Downs for recovery"))
                {
                    if (UiGui.Checkbox("Use Phoenix Downs for recovery", ref phoenixRecovery))
                    {
                        config.UsePhoenixDownsForRecovery = phoenixRecovery;
                        SaveEditingAccount();
                    }
                    HelpMarker("Recover party members in four-player dungeons and outdoors; yield to a party healer within 20 yalms.");
                    DrawDefaultSettingSyncButton("Use Phoenix Downs for recovery");
                }

                var reviveAnyone = config.ReviveAnyoneOutdoors;
                using (UiGui.SettingRow("Revive anyone within range outdoors"))
                {
                    if (UiGui.Checkbox("Revive anyone within range outdoors", ref reviveAnyone))
                    {
                        config.ReviveAnyoneOutdoors = reviveAnyone;
                        SaveEditingAccount();
                    }
                    HelpMarker("Additionally revive non-party players within 15 yalms outdoors. Party members and healers have priority. Never approach strangers.");
                    DrawDefaultSettingSyncButton("Revive anyone within range outdoors");
                }

                var phoenixInCombat = config.AllowPhoenixDownInCombat;
                using (UiGui.SettingRow("Allow Phoenix Down use during combat"))
                {
                    if (UiGui.Checkbox("Allow Phoenix Down use during combat", ref phoenixInCombat))
                    {
                        config.AllowPhoenixDownInCombat = phoenixInCombat;
                        SaveEditingAccount();
                    }
                    HelpMarker("Applies in dungeons and outdoors. Off waits for the rescuer to leave combat before approaching or using an item; current combat may finish, but new pulls stay blocked. On still respects native item availability and every other recovery gate.");
                    DrawDefaultSettingSyncButton("Allow Phoenix Down use during combat");
                }
            }, 0);

            UiGui.LcarsPanel("##RecoverySection1", () =>
            {
                UiGui.SettingsSection("Recovery limit");
                RecoveryFlag("Full stickiness", config.PhoenixFullStickiness, value => config.PhoenixFullStickiness = value);
                UiGui.TextWrapped("Keep trying until revival; a nearby party healer takes priority.");
                ImGui.BeginDisabled(config.PhoenixFullStickiness);
                ImGui.Indent(8 * MaterialTheme.Metrics.Scale);
                var mode = config.PhoenixRecoveryLimit;
                if (UiGui.RadioButton("Time limit", mode == PhoenixRecoveryLimitMode.Time))
                {
                    config.PhoenixRecoveryLimit = PhoenixRecoveryLimitMode.Time;
                    SaveEditingAccount();
                }
                ImGui.SameLine();
                ImGui.BeginDisabled(mode != PhoenixRecoveryLimitMode.Time);
                ImGui.SetNextItemWidth(90 * MaterialTheme.Metrics.Scale);
                var seconds = config.PhoenixRecoverySeconds;
                if (UiGui.InputInt("##PhoenixRecoverySeconds", ref seconds))
                {
                    config.PhoenixRecoverySeconds = Math.Max(1, seconds);
                    SaveEditingAccount();
                }
                ImGui.EndDisabled();
                ImGui.SameLine(); UiGui.Text("seconds");
                if (UiGui.RadioButton("Started casts", mode == PhoenixRecoveryLimitMode.StartedCasts))
                {
                    config.PhoenixRecoveryLimit = PhoenixRecoveryLimitMode.StartedCasts;
                    SaveEditingAccount();
                }
                ImGui.SameLine();
                ImGui.BeginDisabled(mode != PhoenixRecoveryLimitMode.StartedCasts);
                ImGui.SetNextItemWidth(90 * MaterialTheme.Metrics.Scale);
                var casts = config.PhoenixRecoveryStartedCasts;
                if (UiGui.InputInt("##PhoenixRecoveryStartedCasts", ref casts))
                {
                    config.PhoenixRecoveryStartedCasts = Math.Max(1, casts);
                    SaveEditingAccount();
                }
                ImGui.EndDisabled();
                ImGui.SameLine(); UiGui.Text("casts");
                ImGui.Unindent(8 * MaterialTheme.Metrics.Scale);
                ImGui.EndDisabled();
                DrawDefaultSettingSyncButton("Phoenix Down recovery limits");
                UiGui.TextWrapped("Only actual cast starts count; waiting without a cast can continue indefinitely.");
            }, 1);
            UiGui.LcarsPanel("##RecoverySection2", () =>
            {
                UiGui.SettingsSection("Give up immediately when");
                RecoveryFlag("No Phoenix Down available", config.PhoenixGiveUpWithoutItem, value => config.PhoenixGiveUpWithoutItem = value);
                RecoveryFlag("Corpse is unreachable", config.PhoenixGiveUpUnreachable, value => config.PhoenixGiveUpUnreachable = value);
                RecoveryFlag("ADS recovery support is unavailable", config.PhoenixGiveUpWithoutAds, value => config.PhoenixGiveUpWithoutAds = value);
                UiGui.TextWrapped("Release recovery holds and ignore these deaths until a new death.");
            }, 2);
        }, () =>
        {
            UiGui.LcarsPanel("##RecoverySection3", () =>
            {
                UiGui.SettingsSection("Resurrection");
                UiGui.TextWrapped("Raise offers are accepted automatically while FrenRider is enabled.");
            }, 0);
            UiGui.LcarsPanel("##RecoverySection4", () =>
            {
                UiGui.SettingsSection("Respawn");
                var respawnOutsideDuties = config.RespawnOutsideDuties;
                using (UiGui.SettingRow("Respawn after death outside duties after"))
                {
                    if (UiGui.Checkbox("Respawn after death outside duties after", ref respawnOutsideDuties))
                    {
                        config.RespawnOutsideDuties = respawnOutsideDuties;
                        SaveEditingAccount();
                    }

                    var respawnDelay = Math.Max(1, config.RespawnOutsideDutiesDelaySeconds);
                    if (respawnDelay != config.RespawnOutsideDutiesDelaySeconds)
                    {
                        config.RespawnOutsideDutiesDelaySeconds = respawnDelay;
                        SaveEditingAccount();
                    }

                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(120);
                    if (UiGui.InputInt("seconds##RespawnOutsideDutiesDelay", ref respawnDelay))
                    {
                        config.RespawnOutsideDutiesDelaySeconds = Math.Max(1, respawnDelay);
                        SaveEditingAccount();
                    }
                    ImGui.SameLine(); UiGui.TextDisabled("s");
                    HelpMarker("After remaining continuously unconscious outside duties for this delay, open the Return prompt and accept it. Minimum: 1 second. Default: 60.");

                    DrawDefaultSettingSyncButton("Respawn after death outside duties");
                }

                var respawnInsideDuties = config.RespawnInsideDuties;
                using (UiGui.SettingRow("Respawn after death inside duties after"))
                {
                    if (UiGui.Checkbox("Respawn after death inside duties after", ref respawnInsideDuties))
                    {
                        config.RespawnInsideDuties = respawnInsideDuties;
                        SaveEditingAccount();
                    }

                    var respawnInsideDelay = Math.Max(1, config.RespawnInsideDutiesDelaySeconds);
                    if (respawnInsideDelay != config.RespawnInsideDutiesDelaySeconds)
                    {
                        config.RespawnInsideDutiesDelaySeconds = respawnInsideDelay;
                        SaveEditingAccount();
                    }

                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(120);
                    if (UiGui.InputInt("seconds##RespawnInsideDutiesDelay", ref respawnInsideDelay))
                    {
                        config.RespawnInsideDutiesDelaySeconds = Math.Max(1, respawnInsideDelay);
                        SaveEditingAccount();
                    }
                    ImGui.SameLine(); UiGui.TextDisabled("s");
                    HelpMarker("Inside-duty timed Return. A confirmed full-party wipe also returns when this option is off.");

                    DrawDefaultSettingSyncButton("Respawn after death inside duties");
                }
                UiGui.TextWrapped("Full-party wipes always return after the inside-duty delay. Raise and active revival take priority.");
            }, 1);
        });
    }

    private void RecoveryFlag(string label, bool value, Action<bool> set)
    {
        using (UiGui.SettingRow(label))
        {
            if (UiGui.Checkbox(label, ref value))
            {
                set(value);
                SaveEditingAccount();
            }
            DrawDefaultSettingSyncButton(label);
        }
    }

    private void DrawChocoboTab(CharacterConfig config)
    {

        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("Chocobo");
        MaterialSettings.Columns("##ChocoboGroups", Math.Max(UiGui.SettingsMinimum("Automatically allocate Chocobo skills", "Companion Stance"), 520 * MaterialTheme.Metrics.Scale), () =>
        {
            UiGui.LcarsPanel("##ChocoboSection0", () =>
            {
                UiGui.SettingsSection("Manual purchasing");
                var foodPreview = ChocoboFoodName(config.ChocoboFoodItemId);
                using (UiGui.SettingRow("Companion food"))
                {
                    var foodComboOpen = UiGui.BeginCombo("Companion food", foodPreview);
                    if (!foodComboOpen && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        MaterialText.SetTooltip(ChocoboFoodTooltip(config.ChocoboFoodItemId));
                    if (foodComboOpen)
                    {
                        try
                        {
                            foreach (var food in ChocoboFoods)
                            {
                                var selected = config.ChocoboFoodItemId == food.ItemId;
                                if (UiGui.Selectable($"##ChocoboFood{food.ItemId}", selected, UiText.T(food.Name)))
                                {
                                    config.ChocoboFoodItemId = food.ItemId;
                                    SaveEditingAccount();
                                }
                                if (ImGui.IsItemHovered())
                                    MaterialText.SetTooltip(ChocoboFoodTooltip(food.ItemId));
                                if (selected) ImGui.SetItemDefaultFocus();
                            }
                        }
                        finally { UiGui.EndCombo(); }
                    }
                    DrawDefaultSettingSyncButton("Companion food");
                }

                var canPurchase = Plugin.ClientState.IsLoggedIn
                    && configManager.TryGetLocalActiveConfig(out var activePurchaseConfig)
                    && ReferenceEquals(config, activePurchaseConfig);
                UiGui.TextDisabled("Buy fills stock once. Active character only.");
                var shopRoot = ImGui.GetID("");
                using (MaterialTable.PushControls())
                using (MaterialTable.PushTightRows())
                {
                    if (ImGui.BeginTable("##CompanionSupplyTargets", IsDefaultConfigSelected() ? 5 : 4,
                        ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.NoSavedSettings))
                    {
                        try
                        {
                            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
                            ImGui.TableSetupColumn("Target", ImGuiTableColumnFlags.WidthFixed, 85 * MaterialTheme.Metrics.Scale);
                            ImGui.TableSetupColumn("On hand", ImGuiTableColumnFlags.WidthFixed, Math.Max(55 * MaterialTheme.Metrics.Scale, MaterialText.Measure(UiText.T("On hand")).X + 12 * MaterialTheme.Metrics.Scale));
                            ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, Math.Max(MaterialText.Measure(UiText.T("BUY GREENS")).X,
                                MaterialText.Measure(UiText.T("BUY FOOD")).X) + 2 * ImGui.GetStyle().FramePadding.X + 4 * MaterialTheme.Metrics.Scale);
                            if (IsDefaultConfigSelected()) ImGui.TableSetupColumn("Sync", ImGuiTableColumnFlags.WidthFixed,
                                MaterialText.Measure(UiText.T("Sync all")).X + 2 * ImGui.GetStyle().FramePadding.X);
                            UiGui.TableHeadersRow();
                            SupplyRow(true);
                            SupplyRow(false);
                        }
                        finally { ImGui.EndTable(); }
                    }
                }
                if (UiGui.Button("Stop companion purchasing")) plugin.StopChocoboPurchasing();
                if (ImGui.IsItemHovered()) UiGui.SetTooltip("Purchasing status (active character)");
                UiGui.TextDisabled(plugin.ChocoboPurchaseStatus);
                UiGui.TextColored(UiHelpers.Yellow, "Vath food requires The Naming of Vath.");

                void SupplyRow(bool greens)
                {
                    var itemId = greens ? (int)GameHelpers.GysahlGreensItemId : config.ChocoboFoodItemId;
                    var stock = canPurchase ? GameHelpers.GetCompanionSupplyStock(itemId) : -1;
                    var target = greens ? config.ChocoboGreensStockTarget : config.ChocoboFoodStockTarget;
                    var targetId = greens ? "Gysahl Greens stock target" : "Companion food stock target";
                    ImGui.TableNextRow();
                    ImGuiP.PushOverrideID(shopRoot);
                    try
                    {
                        ImGui.TableSetColumnIndex(0);
                        UiGui.Text(greens ? "Gysahl Greens" : ChocoboFoodName(config.ChocoboFoodItemId));
                        if (!greens && ImGui.IsItemHovered()) MaterialText.SetTooltip(ChocoboFoodTooltip(config.ChocoboFoodItemId));
                        ImGui.TableSetColumnIndex(1);
                        ImGui.SetNextItemWidth(-1);
                        ImGuiP.PushOverrideID(ImGui.GetID(targetId));
                        bool changed;
                        try { changed = ImGui.InputInt("", ref target, 0, 0); }
                        finally { ImGui.PopID(); }
                        if (changed)
                        {
                            if (greens) config.ChocoboGreensStockTarget = Math.Max(0, target);
                            else config.ChocoboFoodStockTarget = Math.Max(0, target);
                            SaveEditingAccount();
                        }
                        ImGui.TableSetColumnIndex(2); UiGui.Text(stock < 0 ? "-" : stock.ToString());
                        ImGui.TableSetColumnIndex(3);
                        ImGui.BeginDisabled(!canPurchase);
                        try
                        {
                            if (UiGui.Button(greens ? "BUY GREENS" : "BUY FOOD"))
                            {
                                if (greens) plugin.PurchaseChocoboGreensNow();
                                else plugin.PurchaseChocoboFoodNow();
                            }
                        }
                        finally { ImGui.EndDisabled(); }
                        if (!greens && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            MaterialText.SetTooltip(ChocoboFoodTooltip(config.ChocoboFoodItemId));
                        if (IsDefaultConfigSelected())
                        {
                            ImGui.TableSetColumnIndex(4);
                            DrawDefaultSettingSyncButton(targetId, inline: false);
                        }
                    }
                    finally { ImGui.PopID(); }
                }
            }, 0);

            UiGui.LcarsPanel("##ChocoboSection1", () =>
            {
                UiGui.SettingsSection("Summon & Stance", "Companion Stance");
                // Summon Chocobo
                var forceGysahl = config.ForceGysahl;
                using (UiGui.SettingRow("Summon Chocobo"))
                {
                    if (UiGui.Checkbox("Summon Chocobo", ref forceGysahl))
                    {
                        config.ForceGysahl = forceGysahl;
                        SaveEditingAccount();
                    }
                    HelpMarker("Auto-summon chocobo companion using Gysahl Greens when timer is low.\nWill not summon in sanctuaries or duties.");

                    DrawDefaultSettingSyncButton("Summon Chocobo");
                }

                // Show greens count when enabled
                if (config.ForceGysahl)
                {
                    var greensCount = GameHelpers.GetInventoryItemCount(GameHelpers.GysahlGreensItemId);
                    var buddyTime = GameHelpers.GetBuddyTimeRemaining();
                    var mins = (int)(buddyTime / 60);
                    var secs = (int)(buddyTime % 60);
                    var timerText = buddyTime > 0 ? UiText.F("{0}m{1:D2}s", mins, secs) : UiText.T("Not summoned");
                    var greensColor = greensCount > 0 ? new Vector4(0.3f, 1f, 0.3f, 1) : new Vector4(1f, 0.3f, 0.3f, 1);
                    UiGui.Text("      ");
                    ImGui.SameLine();
                    UiGui.TextColored(greensColor, UiText.F("Gysahl Greens: {0}", greensCount));
                    ImGui.SameLine();
                    UiGui.TextColored(new Vector4(0.5f, 0.5f, 0.5f, 1), " | " + UiText.F("Timer: {0}", timerText));
                }

                // Companion Stance (dropdown)
                var companionIdx = Array.IndexOf(CompanionStances, config.CompanionStrat);
                if (companionIdx < 0) companionIdx = 0;
                using (UiGui.SettingRow("Companion Stance"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Companion Stance", ref companionIdx, CompanionStances, CompanionStances.Length))
                    {
                        config.CompanionStrat = CompanionStances[companionIdx];
                        SaveEditingAccount();
                    }
                    HelpMarker("Chocobo companion battle stance.\nControls how your companion behaves in combat.");

                    DrawDefaultSettingSyncButton("Companion Stance");
                }
            }, 1);
            UiGui.LcarsPanel("##ChocoboSection2", () =>
            {
                UiGui.SettingsSection("Feeding");
                var autoFeed = config.ChocoboAutoFeed;
                using (UiGui.SettingRow("Automatically feed Chocobo"))
                {
                    if (UiGui.Checkbox("Automatically feed Chocobo", ref autoFeed))
                    {
                        config.ChocoboAutoFeed = autoFeed;
                        SaveEditingAccount();
                    }
                    DrawDefaultSettingSyncButton("Automatically feed Chocobo");
                }
                HelpMarker("These settings belong to the profile being edited. Feed and Stop use the active character's runtime profile.");
                ImGui.BeginDisabled(!Plugin.ClientState.IsLoggedIn || !configManager.TryGetLocalActiveConfig(out _));
                if (UiGui.Button("Feed companion now")) plugin.FeedChocoboNow();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)
                    && configManager.TryGetActiveConfig(out var feedingConfig) && feedingConfig != null)
                    MaterialText.SetTooltip(ChocoboFoodTooltip(feedingConfig.ChocoboFoodItemId));
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (UiGui.Button("Stop companion feeding")) plugin.StopChocoboFeeding();
                UiGui.Text("Feeding status (active character)");
                UiGui.TextDisabled(plugin.ChocoboFoodStatus);
            }, 2);
        }, () =>
        {
            UiGui.LcarsPanel("##ChocoboSection3", () =>
            {
                UiGui.SettingsSection("Skill allocation", "First tree", "Second tree", "Third tree");
                var autoAllocateSkills = config.ChocoboAutoAllocateSkills;
                using (UiGui.SettingRow("Automatically allocate Chocobo skills"))
                {
                    if (UiGui.Checkbox("Automatically allocate Chocobo skills", ref autoAllocateSkills))
                    {
                        config.ChocoboAutoAllocateSkills = autoAllocateSkills;
                        SaveEditingAccount();
                    }
                    HelpMarker("Completes the first chosen tree before the next. Waits when the next skill costs more points than are available.");
                    DrawDefaultSettingSyncButton("Automatically allocate Chocobo skills");
                }
                DrawChocoboSkillPriority(config);
                HelpMarker("These settings belong to the profile being edited. Allocate and Stop use the active character's runtime profile.");
                ImGui.BeginDisabled(!Plugin.ClientState.IsLoggedIn || !configManager.TryGetLocalActiveConfig(out _));
                if (UiGui.Button("Allocate skills now")) plugin.AllocateChocoboSkills();
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (UiGui.Button("Stop skill allocation")) plugin.StopChocoboSkills();
                UiGui.TextDisabled(plugin.ChocoboSkillStatus);
            }, 0);
            UiGui.LcarsPanel("##ChocoboSection4", () =>
            {
                UiGui.SettingsSection("Current companion");
                HelpMarker("These values describe the active character, regardless of the profile being edited.");
                if (GameHelpers.TryReadCompanion(out var companion))
                {
                    UiGui.Text(UiText.F("Rank: {0} | Stars: {1}", companion.Rank, companion.Stars));
                    UiGui.Text(UiText.F("Experience: {0}", companion.CurrentXp) + " · " + UiText.F("Unused skill points: {0}", companion.SkillPoints));
                    UiGui.TextWrapped(UiText.F("Defender level: {0}", companion.DefenderLevel) + " · "
                        + UiText.F("Attacker level: {0}", companion.AttackerLevel) + " · " + UiText.F("Healer level: {0}", companion.HealerLevel));
                }
                else
                    UiGui.TextDisabled("No companion data available. Log in to inspect it.");
                ImGui.BeginDisabled(Plugin.ObjectTable.LocalPlayer is null);
                if (UiGui.Button("Open game Companion window"))
                    companionWindowStatus = GameHelpers.TryOpenCompanionWindow()
                        ? "Companion window requested." : "Companion window is unavailable.";
                ImGui.EndDisabled();
                if (companionWindowStatus.Length > 0) UiGui.TextWrapped(companionWindowStatus);
            }, 1);
            UiGui.LcarsPanel("##ChocoboSection5", () =>
            {
                UiGui.SettingsSection("Reload testing");
                var probeAfterReload = configuration.ChocoboProbeAfterReload;
                using (UiGui.SettingRow("Run Companion discovery after reload"))
                {
                    if (UiGui.Checkbox("Run Companion discovery after reload", ref probeAfterReload))
                        plugin.SetChocoboProbeAfterReload(probeAfterReload);
                }
                HelpMarker("Runs one read-only Companion probe per plugin load. Changing this switch takes effect on the next reload.");
                if (UiGui.Button("Run Companion discovery now")) plugin.RunChocoboProbe();
                if (UiGui.Button("Stop Companion discovery")) plugin.StopChocoboProbe();
                UiGui.TextDisabled(plugin.ChocoboProbeStatus);
            }, 2);
        });
    }

    private void DrawChocoboSkillPriority(CharacterConfig config)
    {
        var saved = config.ChocoboSkillPriority;
        var valid = saved is { Count: >= 1 and <= 3 } &&
                    saved.All(tree => tree is >= 0 and <= 2) && saved.Distinct().Count() == saved.Count;
        var order = new[] { -1, -1, -1 };
        if (valid)
            saved!.CopyTo(order);
        else
            UiGui.TextDisabled("Invalid skill priority in this profile. Choose a first skill tree.");

        for (var index = 0; index < order.Length; index++)
        {
            var choices = new List<int>();
            var labels = new List<string>();
            if (index > 0 || order[index] < 0)
            {
                choices.Add(-1);
                labels.Add(index == 0 ? "Choose a skill tree" : "None");
            }
            for (var tree = 0; tree < ChocoboSkillTrees.Length; tree++)
            {
                if (order[index] < 0 && order.Contains(tree)) continue;
                choices.Add(tree);
                labels.Add(ChocoboSkillTrees[tree]);
            }
            var choice = choices.IndexOf(order[index]);
            using (UiGui.SettingRow(ChocoboSkillPriorityLabels[index]))
            {
                ImGui.BeginDisabled(index > 0 && order[index - 1] < 0);
                if (UiGui.Combo(ChocoboSkillPriorityLabels[index], ref choice, labels.ToArray(), labels.Count))
                {
                    var selected = choices[choice];
                    if (selected >= 0)
                    {
                        var previousIndex = Array.IndexOf(order, selected);
                        if (previousIndex >= 0) order[previousIndex] = order[index];
                    }
                    order[index] = selected;
                    config.ChocoboSkillPriority = order.Where(tree => tree >= 0).ToList();
                    Array.Fill(order, -1);
                    config.ChocoboSkillPriority.CopyTo(order);
                    SaveEditingAccount();
                }
                ImGui.EndDisabled();
                if (index == order.Length - 1) DrawDefaultSettingSyncButton("Skill priority");
            }
        }
    }

    private void DrawDistanceTab(CharacterConfig config)
    {
        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("Follow");
        MaterialSettings.Columns("##FollowGroups", UiGui.SettingsMinimum("Cling Type (Duty)", "Max Follow Distance (Foray)"), () =>
        {
            UiGui.LcarsPanel("##FollowSection0", () =>
            {
                UiGui.SettingsSection("Navigation", "Cling Distance", "Cling Type", "Cling Type (Duty)");
                var cling = config.Cling;
                using (UiGui.SettingRow("Cling Distance"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.InputFloat("Cling Distance", ref cling, 0.5f, 1.0f, "%.3f"))
                    {
                        config.Cling = cling;
                        SaveEditingAccount();
                    }
                    HelpMarker("Distance threshold (yalms) to start following fren.\nWhen you are farther than this from fren, navigation begins.");
                    DrawDefaultSettingSyncButton("Cling Distance");
                }

                // Cling Type (no CBT)
                var clingType = config.ClingType;
                using (UiGui.SettingRow("Cling Type"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Cling Type", ref clingType, ClingTypes, ClingTypes.Length))
                    {
                        config.ClingType = clingType;
                        SaveEditingAccount();
                    }
                    HelpMarker("Navigation method to reach fren.\nNavMesh: VNavmesh plugin pathfinding (recommended)\nVisland: Alternative navigation\nBossMod Follow: Uses BossMod's follow leader\nVanilla Follow: Game's built-in /follow");
                    DrawDefaultSettingSyncButton("Cling Type");
                }

                var clingTypeDuty = config.ClingTypeDuty;
                using (UiGui.SettingRow("Cling Type (Duty)"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Cling Type (Duty)", ref clingTypeDuty, ClingTypes, ClingTypes.Length))
                    {
                        config.ClingTypeDuty = clingTypeDuty;
                        SaveEditingAccount();
                    }
                    HelpMarker("Navigation method to use inside duties.\nMay need a different method than overworld.");
                    DrawDefaultSettingSyncButton("Cling Type (Duty)");
                }
            }, 0);
            UiGui.LcarsPanel("##FollowSection1", () =>
            {
                UiGui.SettingsSection("Personal space", "Social Distance", "Social Distance Indoors", "Wiggle");
                var sd = config.SocialDistancing;
                using (UiGui.SettingRow("Social Distance (yalms)"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.InputFloat("Social Distance (yalms)", ref sd, 0.5f, 1.0f, "%.3f"))
                    {
                        config.SocialDistancing = sd;
                        SaveEditingAccount();
                    }
                    HelpMarker("Minimum distance to maintain from fren in outdoor/foray zones.\nPrevents characters from stacking on top of each other (less bot-like).\nSet to 0 to disable.");
                    DrawDefaultSettingSyncButton("Social Distance");
                }

                var sdIndoors = config.SocialDistancingIndoors;
                using (UiGui.SettingRow("Social Distance Indoors"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Social Distance Indoors", ref sdIndoors, OnOff, OnOff.Length))
                    {
                        config.SocialDistancingIndoors = sdIndoors;
                        SaveEditingAccount();
                    }
                    HelpMarker("Enable social distancing indoors too.\nOff by default. Turn on if you want spacing in dungeons.");
                    DrawDefaultSettingSyncButton("Social Distance Indoors");
                }

                var xw = config.SocialDistanceXWiggle;
                using (UiGui.SettingRow("Wiggle"))
                {
                    UiGui.SettingLabel();
                    ImGui.SameLine(); UiGui.Text("X");

                    UiGui.SettingFieldWidth(100 * MaterialTheme.Metrics.Scale);
                    if (UiGui.InputFloat("X Wiggle (+/- yalms)", ref xw, 0.1f, 0.5f, "%.3f"))
                    {
                        config.SocialDistanceXWiggle = xw;
                        SaveEditingAccount();
                    }
                    ImGui.SameLine(); UiGui.TextDisabled("y");
                    var zw = config.SocialDistanceZWiggle;
                    ImGui.SameLine(); UiGui.Text("Z");

                    UiGui.SettingFieldWidth(100 * MaterialTheme.Metrics.Scale);
                    if (UiGui.InputFloat("Z Wiggle (+/- yalms)", ref zw, 0.1f, 0.5f, "%.3f"))
                    {
                        config.SocialDistanceZWiggle = zw;
                        SaveEditingAccount();
                    }
                    ImGui.SameLine(); UiGui.TextDisabled("y");
                    HelpMarker("Random variance on X axis during social distancing.\nAdds natural-looking movement variance.");
                    HelpMarker("Random variance on Z axis during social distancing.");
                    DrawDefaultSettingSyncButton("X Wiggle");
                    DrawDefaultSettingSyncButton("Z Wiggle");
                }
            }, 1);

            UiGui.LcarsPanel("##FollowSection2", () =>
            {
                UiGui.SettingsSection("Distance limits", "Max Follow Distance", "Max Follow Distance (Foray)", "Extra distance");
                var maxB = config.MaxBistance;
                using (UiGui.SettingRow("Max Follow Distance"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.InputFloat("Max Follow Distance", ref maxB))
                    {
                        config.MaxBistance = maxB;
                        SaveEditingAccount();
                    }
                    HelpMarker("Maximum distance (yalms) to chase fren.\nBeyond this, stop following to avoid zone-hopping.");
                    DrawDefaultSettingSyncButton("Max Follow Distance");
                }

                var maxBf = config.MaxBistanceForay;
                using (UiGui.SettingRow("Max Follow Distance (Foray)"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.InputFloat("Max Follow Distance (Foray)", ref maxBf))
                    {
                        config.MaxBistanceForay = maxBf;
                        SaveEditingAccount();
                    }
                    HelpMarker("Max follow distance in forays (Eureka/Bozja).\nLower value to avoid mini-aetheryte transition issues.");
                    DrawDefaultSettingSyncButton("Max Follow Distance (Foray)");
                }

                var dd = config.DDDistance;
                using (UiGui.SettingRow("Extra distance"))
                {
                    UiGui.SettingLabel();
                    ImGui.SameLine(); UiGui.Text("DD");

                    UiGui.SettingFieldWidth(100 * MaterialTheme.Metrics.Scale);
                    if (UiGui.InputFloat("DD Extra Distance", ref dd))
                    {
                        config.DDDistance = dd;
                        SaveEditingAccount();
                    }
                    ImGui.SameLine(); UiGui.TextDisabled("y");
                    var fd = config.FDistance;
                    ImGui.SameLine(); UiGui.Text("FATE");

                    UiGui.SettingFieldWidth(100 * MaterialTheme.Metrics.Scale);
                    if (UiGui.InputFloat("FATE Extra Distance", ref fd))
                    {
                        config.FDistance = fd;
                        SaveEditingAccount();
                    }
                    ImGui.SameLine(); UiGui.TextDisabled("y");
                    HelpMarker("Extra distance added to cling in Deep Dungeons.\nPrevents constant chasing in PotD/HoH.");
                    HelpMarker("Reserved for future autosync FATE behavior.\nCurrent follow distance does not change on FATE join or leave.");
                    DrawDefaultSettingSyncButton("DD Extra Distance");
                    DrawDefaultSettingSyncButton("FATE Extra Distance");
                }
            }, 2);
        }, () =>
        {
            UiGui.LcarsPanel("##FollowSection3", () =>
            {
                UiGui.SettingsSection("FATE behavior");
                var autoSyncFate = config.AutoSyncFate;
                using (UiGui.SettingRow("Auto Sync FATE"))
                {
                    if (UiGui.Checkbox("Auto Sync FATE", ref autoSyncFate))
                    {
                        config.AutoSyncFate = autoSyncFate;
                        SaveEditingAccount();
                    }
                    ImGui.SameLine();
                    if (UiGui.SmallButton("DISABLE PANDORA's BOX"))
                    {
                        GameHelpers.SendChatCommand("/xldisableplugin Pandora's Box", "[FR][FATE-SYNC]");
                    }
                    HelpMarker("Runs /levelsync on after joining a FATE.\nDefers while mounted or riding pillion.");
                    DrawDefaultSettingSyncButton("Auto Sync FATE");
                }

                var pauseClingForFate = config.PauseClingForFate;
                using (UiGui.SettingRow("Pause cling for FATE"))
                {
                    if (UiGui.Checkbox("Pause cling for FATE", ref pauseClingForFate))
                    {
                        config.PauseClingForFate = pauseClingForFate;
                        SaveEditingAccount();
                    }
                    HelpMarker("While driving your own mount with Fly You Fools, safely land and dismount, then pause cling until the FATE and combat end. Pillion passengers are never dismounted.");
                    DrawDefaultSettingSyncButton("Pause cling for FATE");
                }

                var ignoreFates = config.IgnoreFates;
                using (UiGui.SettingRow("Ignore FATEs"))
                {
                    if (UiGui.Checkbox("Ignore FATEs", ref ignoreFates))
                    {
                        config.IgnoreFates = ignoreFates;
                        SaveEditingAccount();
                    }
                    HelpMarker("Skip automatic FATE sync and FATE preset overrides, and ignore Pause cling for FATE. Ordinary travel and self-defence continue.");
                    DrawDefaultSettingSyncButton("Ignore FATEs");
                }
            }, 0);
            UiGui.LcarsPanel("##FollowSection4", () =>
            {
                UiGui.SettingsSection("Formation & Combat", "Follow in Combat", "Harmonized reset");
                var formation = config.Formation;
                using (UiGui.SettingRow("Formation Following"))
                {
                    if (UiGui.Checkbox("Formation Following", ref formation))
                    {
                        config.Formation = formation;
                        SaveEditingAccount();
                    }
                    HelpMarker("Follow in a formation pattern (8-person grid).\nPositions based on party slot number.\nDisabled during mounting.");
                    DrawDefaultSettingSyncButton("Formation Following");
                }

                var fic = config.FollowInCombat;
                using (UiGui.SettingRow("Follow in Combat"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Follow in Combat", ref fic, FollowInCombatOptions, FollowInCombatOptions.Length))
                    {
                        config.FollowInCombat = fic;
                        SaveEditingAccount();
                    }
                    HelpMarker("Whether to follow fren during combat.\nAuto: Let the plugin decide based on your job/role.");
                    DrawDefaultSettingSyncButton("Follow in Combat");
                }

                var hcr = config.HClingReset;
                using (UiGui.SettingRow("Harmonized Cling Reset Ticks"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.InputInt("Harmonized Cling Reset Ticks", ref hcr))
                    {
                        config.HClingReset = hcr;
                        SaveEditingAccount();
                    }
                    HelpMarker("Number of ticks before harmonized cling resets to 0.\nHandles special logic like DD/FATE force cling.");
                    DrawDefaultSettingSyncButton("Harmonized Cling Reset Ticks");
                }
            }, 1);
            UiGui.LcarsPanel("##FollowSection5", () =>
            {
                UiGui.SettingsSection("Cling exclusions");
                DrawClingExclusions(config);
            }, 2);
        });
    }

    private void DrawClingExclusions(CharacterConfig config)
    {
        UiGui.TextWrapped("Pause cling in these areas. Seek and teleport travel remain available.");
        DrawDefaultSettingSyncButton("Cling exclusions");

        var territories = Plugin.DataManager.GetExcelSheet<TerritoryType>();
        string AreaLabel(uint id)
        {
            var name = territories?.GetRowOrDefault(id)?.PlaceName.ValueNullable?.Name.ToString();
            return string.IsNullOrWhiteSpace(name) ? UiText.F("Area {0}", id) : $"{name} ({id})";
        }

        ImGui.PushID("ClingExclusions");
        try
        {
            if (config.ClingExcludedTerritoryIds.Count == 0)
                UiGui.TextDisabled("No cling exclusions.");

            for (var index = 0; index < config.ClingExcludedTerritoryIds.Count; index++)
            {
                var id = config.ClingExcludedTerritoryIds[index];
                ImGui.PushID(index);
                try
                {
                    MaterialText.Text(AreaLabel(id));
                    ImGui.SameLine();
                    if (UiGui.SmallButton("X##RemoveClingExclusion"))
                    {
                        config.ClingExcludedTerritoryIds.RemoveAt(index);
                        SaveEditingAccount();
                        break;
                    }
                }
                finally { ImGui.PopID(); }
            }

            using (UiGui.SettingRow("Search##ClingExclusionSearch"))
            {
                ImGui.SetNextItemWidth(200);
                UiGui.InputText("Search##ClingExclusionSearch", ref clingExclusionSearch, 128);
            }
            using (UiGui.SettingRow("Area"))
            {
                ImGui.SetNextItemWidth(200);
                if (UiGui.BeginCombo("Area", clingExclusionAreaToAdd == 0
                        ? "Choose an area" : AreaLabel(clingExclusionAreaToAdd)))
                {
                    try
                    {
                        if (territories != null)
                        {
                            foreach (var territory in territories)
                            {
                                var name = territory.PlaceName.ValueNullable?.Name.ToString();
                                if (territory.RowId == 0 || string.IsNullOrWhiteSpace(name))
                                    continue;
                                var label = AreaLabel(territory.RowId);
                                if (!label.Contains(clingExclusionSearch, StringComparison.OrdinalIgnoreCase))
                                    continue;
                                ImGui.PushID((int)territory.RowId);
                                try
                                {
                                    if (UiGui.Selectable("##ClingArea", territory.RowId == clingExclusionAreaToAdd, label))
                                        clingExclusionAreaToAdd = territory.RowId;
                                }
                                finally { ImGui.PopID(); }
                            }
                        }
                    }
                    finally { UiGui.EndCombo(); }
                }
            }

            ImGui.BeginDisabled(clingExclusionAreaToAdd == 0
                || config.ClingExcludedTerritoryIds.Contains(clingExclusionAreaToAdd));
            if (UiGui.SmallButton("Add##ClingExclusion"))
            {
                config.ClingExcludedTerritoryIds.Add(clingExclusionAreaToAdd);
                SaveEditingAccount();
            }
            ImGui.EndDisabled();
        }
        finally { ImGui.PopID(); }
    }

    private void DrawBossModPresetSelector(string label, CharacterConfig config, int selector, BossModPresetCatalog catalog)
    {
        var saved = CombatService.ReadManualPresetSelector(config, selector);
        if (plugin.CombatService.IsCurrentManualPresetSelector(config, selector))
        {
            var resolved = AutorotIpcService.ResolvePresetSelection(saved, catalog);
            if (!string.Equals(saved, resolved, StringComparison.Ordinal))
            {
                CombatService.WriteManualPresetSelector(config, selector, resolved);
                SaveEditingAccount();
                saved = resolved;
            }
        }
        using (UiGui.SettingRow(label))
        {
            ImGui.SetNextItemWidth(200);
            if (UiGui.BeginCombo(label, AutorotIpcService.IsNoPreset(saved) ? UiText.T("(none)") : saved, literalPreview: true))
            {
                try
                {
                    if (UiGui.Selectable("##NoBossModPreset", AutorotIpcService.IsNoPreset(saved), UiText.T("(none)")))
                    {
                        CombatService.WriteManualPresetSelector(config, selector, "none");
                        SaveEditingAccount();
                    }
                    for (var index = 0; index < catalog.DisplayedNames.Count; index++)
                    {
                        var name = catalog.DisplayedNames[index];
                        if (UiGui.Selectable($"##BossModPreset{index}", string.Equals(saved, name, StringComparison.Ordinal), name))
                        {
                            CombatService.WriteManualPresetSelector(config, selector, name);
                            SaveEditingAccount();
                        }
                    }
                }
                finally { UiGui.EndCombo(); }
            }
            HelpMarker("Choose a preset from the selected BossMod provider's complete catalog. None leaves its current preset unchanged.");
            DrawDefaultSettingSyncButton(label);
        }
    }

    private void DrawCombatTab(CharacterConfig config)
    {
        var activeBackend = plugin.AutomationProvider;
        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("Combat");
        UiGui.LcarsPanel("##CombatEffectiveRotation", () =>
        {
            if (configManager.TryGetActiveConfig(out var activeConfig) && activeConfig != null)
            {
                UiGui.Text(UiText.F("Effective rotation: {0} ({1})",
                    plugin.CombatService.GetConfiguredRotationProvider(activeConfig),
                    UiText.T(plugin.ZoneService.CurrentZone == ZoneType.Foray ? "Foray" : "Normal")));
            }
            if (activeBackend == "BMR")
                UiGui.TextDisabled("Combat backend: God Mod Companion (BossMod Reborn)");
            else if (activeBackend == "GodMod")
                UiGui.TextDisabled("Combat backend: GodMod");
            if (IsDefaultConfigSelected())
                UiGui.TextWrapped("DEFAULT CONFIG is a template. Combat uses the active character profile.");
            else if (editingAccountId == configManager.CurrentAccountId && configManager.HasTemporaryProfile &&
                     string.Equals(editingCharacterKey, configManager.ActiveCharacterKey, StringComparison.Ordinal) &&
                     GetEditingRemoteProfile() == null)
                UiGui.TextWrapped("Temporary DAD profile supplies the effective rotation; the controls below edit the saved profile.");
        }, 2);
        UiGui.LcarsPanel("##CombatAutomaticTargetFilter", DrawAutomaticTargetFilterSettings, 1);
        if (GmcAggroControls.IsInstalled)
            UiGui.LcarsPanel("##CombatGmcAggro", () =>
            {
                UiGui.SettingsSection("GMC aggro", "Aggro outside duty", "Aggro in duty");
                if (GmcAggroControls.Draw(config)) SaveEditingAccount();
            }, 1);
        MaterialSettings.Columns("##CombatGroups", UiGui.SettingsMinimum("Rotation Plugin (Foray)", "RSR Operating Mode", "Configure rotation preset manually"), () =>
        {
            UiGui.LcarsPanel("##CombatSection0", () =>
            {
                UiGui.SettingsSection("Rotation", "Rotation Plugin", "Rotation Plugin (Foray)", "Cleanup Mode", "Daedalus Engage Mode");
                // Rotation Plugin (dropdown)
                var rotPlugin = Array.IndexOf(RotationPluginIds, config.RotationPlugin);
                using (UiGui.SettingRow("Rotation Plugin"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Rotation Plugin", ref rotPlugin, RotationPlugins, RotationPlugins.Length))
                    {
                        config.RotationPlugin = RotationPluginIds[rotPlugin];
                        SaveEditingAccount();
                    }
                    HelpMarker("Which rotation automation plugin to use.\nGodMod / GMC: GodMod, or the BossModReborn backend bundled with God Mod Companion when GodMod is absent\nBMR: BossModReborn\nVBM: VanillaBossMod\nRSR: RotationSolver Reborn\nWRATH: Wrath\nDAEDALUS: Daedalus");
                    DrawDefaultSettingSyncButton("Rotation Plugin");
                }

                // Rotation Plugin Foray (dropdown)
                var rotPluginForay = Array.IndexOf(RotationPluginIds, config.RotationPluginForay);
                using (UiGui.SettingRow("Rotation Plugin (Foray)"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Rotation Plugin (Foray)", ref rotPluginForay, RotationPlugins, RotationPlugins.Length))
                    {
                        config.RotationPluginForay = RotationPluginIds[rotPluginForay];
                        SaveEditingAccount();
                    }
                    HelpMarker("Rotation plugin for foray content (Eureka/Bozja).\nWRATH recommended for phantom job support.");
                    DrawDefaultSettingSyncButton("Rotation Plugin (Foray)");
                }

                var isForayContext = plugin.ZoneService.CurrentZone == ZoneType.Foray;
                if (DaedalusTargetModeService.IsEffectiveRotation(
                        config.RotationPlugin,
                        config.RotationPluginForay,
                        isForayContext))
                {
                    var daedalusTargetMode = (int)config.DaedalusTargetMode;
                    using (UiGui.SettingRow("Daedalus Engage Mode"))
                    {
                        ImGui.SetNextItemWidth(200);
                        if (UiGui.Combo(
                                "Daedalus Engage Mode",
                                ref daedalusTargetMode,
                                DaedalusTargetModes,
                                DaedalusTargetModes.Length))
                        {
                            config.DaedalusTargetMode = Enum.IsDefined(typeof(DaedalusTargetMode), daedalusTargetMode)
                                ? (DaedalusTargetMode)daedalusTargetMode
                                : DaedalusTargetMode.None;
                            SaveEditingAccount();
                            if (ReferenceEquals(config, configManager.GetActiveConfig()))
                                plugin.DaedalusTargetModeService.Apply(config.DaedalusTargetMode, notifyUser: true);
                        }
                        HelpMarker("Party engage mode sent through Daedalus LAN coordination.\nFocus requires a living enemy hard target.\nNone, Split, and Kill Adds preserve Daedalus's current focus and off-tank assignments.");
                        DrawDefaultSettingSyncButton("Daedalus Engage Mode");
                    }
                }


                var cleanupMode = config.CleanupMode == FrenRiderCleanupMode.TurnEverythingOff ? 1 : 0;
                using (UiGui.SettingRow("Cleanup Mode"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Cleanup Mode", ref cleanupMode, CleanupModes, CleanupModes.Length))
                    {
                        config.CleanupMode = cleanupMode == 1
                            ? FrenRiderCleanupMode.TurnEverythingOff
                            : FrenRiderCleanupMode.RestoreSnapshot;
                        SaveEditingAccount();
                    }
                    HelpMarker("Restore snapshot: put captured BMR/VBM AI on/off, follow, movement, CBT fields, and Daedalus enabled state back on /fr off.\nTurn everything off: disable BMR/VBM AI, CBT AutoFollow, RotationSolverReborn, Daedalus, and Wrath auto if FrenRider started it.");
                    DrawDefaultSettingSyncButton("Cleanup Mode");
                }
            }, 0);
            UiGui.LcarsPanel("##CombatSection1", () =>
            {
                UiGui.SettingsSection("RSR options", "RSR Operating Mode", "RSR Aggro Type");
                // RSR Operating Mode (dropdown)
                var rotType = config.RotationType;
                using (UiGui.SettingRow("RSR Operating Mode"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("RSR Operating Mode", ref rotType, RsrOperatingModes, RsrOperatingModes.Length))
                    {
                        config.RotationType = rotType;
                        SaveEditingAccount();
                    }
                    HelpMarker("RSR operating mode when RSR is the selected rotation plugin.\nAuto: Full auto.\nManual: Manual targeting mode.\nNone: Don't let FrenRider change the current rotation state.\nSupport: Uses RSR's plugin-managed support mode.");
                    DrawDefaultSettingSyncButton("RSR Operating Mode");
                }

                var rsrAggroType = config.RsrAggroType;
                using (UiGui.SettingRow("RSR Aggro Type"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("RSR Aggro Type", ref rsrAggroType, RsrAggroTypes, RsrAggroTypes.Length))
                    {
                        config.RsrAggroType = rsrAggroType;
                        SaveEditingAccount();
                    }
                    HelpMarker("Hostile target selection sent to RotationSolver Reborn through its typed settings IPC.");
                    DrawDefaultSettingSyncButton("RSR Aggro Type");
                }
            }, 1);
            UiGui.LcarsPanel("##CombatSection2", () =>
            {
                UiGui.SettingsSection("Movement & Targeting", "BossMod AI", "Positional", "Max AI Distance", "LB Threshold %");
                // BossMod AI (dropdown)
                var bossModAI = config.BossModAI;
                using (UiGui.SettingRow("BossMod AI"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("BossMod AI", ref bossModAI, BossModAIOptions, BossModAIOptions.Length))
                    {
                        config.BossModAI = bossModAI;
                        SaveEditingAccount();
                    }
                    HelpMarker("On: enable the selected BossMod AI implementation for combat.\nOff: send BMR and VBM AI off commands while preserving the rest of FrenRider's combat setup.");
                    DrawDefaultSettingSyncButton("BossMod AI");
                }

                var dontMoveWhileCasting = configuration.DontMoveWhileCasting;
                using (UiGui.SettingRow("Don't move while casting"))
                {
                    if (UiGui.Checkbox("Don't move while casting", ref dontMoveWhileCasting))
                    {
                        configuration.DontMoveWhileCasting = dontMoveWhileCasting;
                        configuration.Save();
                        plugin.BossModActionTweaksService.ApplyDontMoveWhileCasting(dontMoveWhileCasting);
                    }
                    HelpMarker("Global setting. On plugin load and whenever it changes, applies casting movement lock to loaded combat providers, including God Mod Companion.");

                }
                var actionTweaks = plugin.BossModActionTweaksService;
                if (actionTweaks.HasResult && (!actionTweaks.HasNotLoadedTargets || activeBackend is null))
                {
                    var statusColor = actionTweaks.HasFailures
                        ? UiHelpers.Red
                        : actionTweaks.HasNotLoadedTargets
                            ? UiHelpers.Yellow
                            : UiHelpers.Green;
                    UiGui.TextColored(statusColor, actionTweaks.StatusText);
                }

                // Positional (dropdown)
                var positional = config.PositionalInCombat;
                using (UiGui.SettingRow("Positional"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.Combo("Positional", ref positional, Positionals, Positionals.Length))
                    {
                        config.PositionalInCombat = positional;
                        SaveEditingAccount();
                    }
                    HelpMarker("Combat positional preference.\nFront: Stay in front of target\nRear: Stay behind target\nAny: No preference\nAuto: Let plugin decide based on job");
                    DrawDefaultSettingSyncButton("Positional");
                }

                var maxAIDist = config.MaxAIDistance;
                using (UiGui.SettingRow("Max AI Distance"))
                {
                    ImGui.SetNextItemWidth(200);
                    if (UiGui.InputFloat("Max AI Distance", ref maxAIDist))
                    {
                        config.MaxAIDistance = maxAIDist;
                        SaveEditingAccount();
                    }
                    HelpMarker("Max distance to targets for combat AI.\n424242 = Auto (plugin decides based on job: melee 2.6, caster 10).");
                    DrawDefaultSettingSyncButton("Max AI Distance");
                }
            }, 2);

        }, () =>
        {
            UiGui.LcarsPanel("##CombatSection3", () =>
            {
                UiGui.SettingsSection("BossMod presets", "BM Rotation Preset", "BM Rotation Preset (DD)", "BM Rotation Preset (FATE)");
                var manualPresetConfig = config.ConfigureRotationPresetManually;
                using (UiGui.SettingRow("Configure rotation preset manually"))
                {
                    if (UiGui.Checkbox("Configure rotation preset manually", ref manualPresetConfig))
                    {
                        config.ConfigureRotationPresetManually = manualPresetConfig;
                        SaveEditingAccount();
                    }
                    HelpMarker("Off: FrenRider chooses BossMod presets from your job and rotation provider.\nOn: use the BossMod presets below with any rotation provider. A custom preset may run actions alongside RSR, WRATH or DAEDALUS.");
                    DrawDefaultSettingSyncButton("Configure rotation preset manually");
                }

                if (config.ConfigureRotationPresetManually)
                {
                    var catalog = plugin.AutorotIpcService.ReadPresetCatalog(plugin.CombatService.GetConfiguredRotationProvider(config));
                    DrawBossModPresetSelector("BM Rotation Preset", config, 0, catalog);
                    DrawBossModPresetSelector("BM Rotation Preset (DD)", config, 1, catalog);
                    DrawBossModPresetSelector("BM Rotation Preset (FATE)", config, 2, catalog);
                    if (!catalog.Readable || catalog.DisplayedNames.Count == 0)
                        UiGui.TextDisabled("BossMod preset catalog unavailable or empty; saved selections are retained.");
                }
                else
                {
                    UiGui.TextDisabled("Managed presets: BMR/VBM use FRENRIDER role presets; RSR/WRATH/DAEDALUS use passive role presets.");
                }
            }, 0);
            UiGui.LcarsPanel("##CombatSection4", () =>
            {
                UiGui.SettingsSection("Beastmaster Capture", "Capture HP: >5 levels below", "Capture HP: within 5 levels");
                var catchBeasts = config.TryToCatchBeasts;
                using (UiGui.SettingRow("Try to catch beasts"))
                {
                    if (UiGui.Checkbox("Try to catch beasts", ref catchBeasts))
                    {
                        config.TryToCatchBeasts = catchBeasts;
                        SaveEditingAccount();
                    }
                    HelpMarker("While FrenRider is enabled on Beastmaster, try Capture on eligible living beasts closer than 10 yalms, including passive beasts outside combat.\nPrefers an eligible current target; otherwise automatically targets the nearest eligible beast when Capture is ready.\nSkips owned beasts and enemies above your effective level, and respects both HP thresholds.\nRetries on later cooldowns, including already marked beasts.");
                    DrawDefaultSettingSyncButton("Try to catch beasts");
                }

                var farHp = config.CaptureHpFarBelow;
                using (UiGui.SettingRow("Capture HP: more than 5 levels below you"))
                {
                    ImGui.SetNextItemWidth(120);
                    if (UiGui.InputInt("Capture HP: more than 5 levels below you", ref farHp))
                    {
                        config.CaptureHpFarBelow = farHp;
                        SaveEditingAccount();
                    }
                    DrawDefaultSettingSyncButton("Capture HP: more than 5 levels below you");
                }

                var nearHp = config.CaptureHpNearOrEqual;
                using (UiGui.SettingRow("Capture HP: within 5 levels below you or equal"))
                {
                    ImGui.SetNextItemWidth(120);
                    if (UiGui.InputInt("Capture HP: within 5 levels below you or equal", ref nearHp))
                    {
                        config.CaptureHpNearOrEqual = nearHp;
                        SaveEditingAccount();
                    }
                    HelpMarker("Both HP thresholds accept 1–100%. Exactly five levels below uses this second threshold.\n100% permits Capture on a full-health beast and may initiate combat.");
                    DrawDefaultSettingSyncButton("Capture HP: within 5 levels below you or equal");
                }

                if (UiGui.CollapsingHeader("Saved beasts"))
                {
                    var account = configManager.GetCurrentAccount(editingAccountId);
                    if (!string.IsNullOrEmpty(editingRemoteRowId) || string.IsNullOrEmpty(editingCharacterKey) || account == null)
                    {
                        UiGui.TextWrapped("Select a local character to browse their saved beasts.");
                    }
                    else
                    {
                        account.UnlockedBeasts.TryGetValue(editingCharacterKey, out var owned);
                        UiGui.TextWrapped(owned == null
                            ? "No confirmed list saved yet. This character's list refreshes while on Beastmaster."
                            : "Saved ownership refreshes while on Beastmaster, including when automatic Capture is off.");
                        using var tightRows = plugin.Configuration.UiCompact ? MaterialTable.PushTightRows() : default;
                        if (ImGui.BeginTable("SavedBeasts", 2, ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg,
                                new Vector2(0, 220)))
                        {
                            ImGui.TableSetupColumn("Beast");
                            ImGui.TableSetupColumn("Saved ownership");
                            UiGui.TableHeadersRow();
                            foreach (var entry in plugin.BeastCaptureService.Roster)
                            {
                                ImGui.TableNextRow();
                                ImGui.TableNextColumn();
                                MaterialText.Text(entry.Name);
                                ImGui.TableNextColumn();
                                UiGui.TextUnformatted(owned == null ? "Unknown" : owned.Contains(entry.Id) ? "Owned" : "Missing");
                            }
                            ImGui.EndTable();
                        }
                    }
                }
            }, 1);
            UiGui.LcarsPanel("##CombatSection5", () =>
            {
                UiGui.SettingsSection("Advanced / BMR");
                var obstacleMapsOn = config.ObstacleMapsOn;
                using (UiGui.SettingRow("Obstacle maps on"))
                {
                    if (UiGui.Checkbox("Obstacle maps on", ref obstacleMapsOn))
                    {
                        config.ObstacleMapsOn = obstacleMapsOn;
                        SaveEditingAccount();
                    }
                    HelpMarker("Controls BossMod Reborn only. Default: off. Applies when FrenRider is enabled, regardless of combat provider.");
                    DrawDefaultSettingSyncButton("Obstacle maps on");
                }

                DrawHacksSection(config);
            }, 2);
        });
    }

    private void DrawAutomaticTargetFilterSettings()
    {
        UiGui.SettingsSection("Global targeting default");
        UiGui.TextDisabled("Applies to FrenRider automatic target selection.");
        var global = plugin.Configuration.AutomaticTargetFilter;
        var enabled = global.Enabled;
        UiGui.Checkbox("Automatic target filter", ref enabled);
        var editedGlobal = AutomaticTargetFilterUi.DrawFields(global with { Enabled = enabled });
        if (editedGlobal != global)
        {
            plugin.Configuration.AutomaticTargetFilter = editedGlobal;
            plugin.Configuration.Save();
            global = editedGlobal;
        }
        AutomaticTargetFilterUi.DrawAvailability(configManager.GetEffectiveAutomaticTargetFilter(global).Enabled,
            plugin.CombatService.AutomaticTargetFilterAvailable);

        UiGui.SettingsSection("Character targeting override");
        if (!string.IsNullOrEmpty(editingRemoteRowId) || string.IsNullOrEmpty(editingCharacterKey)
            || configManager.GetCurrentAccount(editingAccountId) is not { } account
            || !account.Characters.TryGetValue(editingCharacterKey, out var saved))
        {
            UiGui.TextDisabled("Select a saved character to edit its targeting override.");
            return;
        }

        var previousMode = saved.AutomaticTargetFilterMode;
        var mode = (int)previousMode;
        bool changed;
        ImGui.PushID("CharacterAutomaticTargetFilter");
        try
        {
            ImGui.SetNextItemWidth(MaterialLayout.FitNextItemWidth(ImGui.GetContentRegionAvail().X, UiHelpers.Scale(200)));
            changed = UiGui.Combo("##CharacterTargetFilterMode", ref mode,
                AutomaticTargetFilterModes, AutomaticTargetFilterModes.Length);
            if (changed)
            {
                if (previousMode == AutomaticTargetFilterMode.Inherit)
                    saved.AutomaticTargetFilter = global;
                saved.AutomaticTargetFilterMode = (AutomaticTargetFilterMode)mode;
            }

            if (saved.AutomaticTargetFilterMode == AutomaticTargetFilterMode.Custom)
            {
                var current = saved.AutomaticTargetFilter;
                var edited = AutomaticTargetFilterUi.DrawFields(current);
                if (edited != current)
                {
                    saved.AutomaticTargetFilter = edited;
                    changed = true;
                }
            }
        }
        finally { ImGui.PopID(); }

        if (changed)
            SaveEditingAccount();
    }

    private static readonly string[] AutomaticTargetFilterModes = ["Inherit global settings", "Off", "Custom targeting"];

    private void DrawHacksSection(CharacterConfig config)
    {
        var reduceRange = config.BmrReduceActivationRangeForOutdoorAreas;
        using (UiGui.SettingRow("BMR reduce activation range for outdoor areas"))
        {
            if (UiGui.Checkbox("BMR reduce activation range for outdoor areas", ref reduceRange))
            {
                config.BmrReduceActivationRangeForOutdoorAreas = reduceRange;
                SaveEditingAccount();
                plugin.AdsReflectionIpcService.QueueImmediateUpdate();
            }
            HelpMarker($"When enabled, FrenRider asks ADS to set BMR MaxLoadDistance to {AdsReflectionIpcService.ReducedOutdoorMaxLoadDistance:0}.");
            DrawDefaultSettingSyncButton("BMR reduce activation range for outdoor areas");
        }

        var disableHunts = config.BmrDisableHuntModules;
        using (UiGui.SettingRow("BMR Disable Hunt Modules"))
        {
            if (UiGui.Checkbox("BMR Disable Hunt Modules", ref disableHunts))
            {
                config.BmrDisableHuntModules = disableHunts;
                SaveEditingAccount();
                plugin.AdsReflectionIpcService.QueueImmediateUpdate();
            }
            HelpMarker("When enabled, FrenRider asks ADS to disable BMR hunt modules.");
            DrawDefaultSettingSyncButton("BMR Disable Hunt Modules");
        }

        var disableQueen = config.BmrDisableQueenLunatender;
        using (UiGui.SettingRow("BMR Disable Queen Lunatender"))
        {
            if (UiGui.Checkbox("BMR Disable Queen Lunatender", ref disableQueen))
            {
                config.BmrDisableQueenLunatender = disableQueen;
                SaveEditingAccount();
                plugin.AdsReflectionIpcService.QueueImmediateUpdate();
            }
            HelpMarker("When enabled, FrenRider asks ADS to disable the BMR Queen Lunatender module.");
            DrawDefaultSettingSyncButton("BMR Disable Queen Lunatender");
        }

        var reflection = plugin.AdsReflectionIpcService;
        var statusColor = !reflection.IsAdsAvailable && reflection.HasPendingActions
            ? UiHelpers.Yellow
            : reflection.StatusText.Contains("unavailable", StringComparison.OrdinalIgnoreCase)
                ? UiHelpers.Yellow
                : UiHelpers.Green;
        UiGui.TextColored(statusColor, $"ADS reflection: {reflection.StatusText}");

        if (reflection.NextAttemptAtUtc is { } nextAttempt && nextAttempt > DateTime.UtcNow)
        {
            var seconds = Math.Max(0, (int)Math.Ceiling((nextAttempt - DateTime.UtcNow).TotalSeconds));
            UiGui.TextColored(UiHelpers.Grey, $"  Next retry/reassert in {seconds}s.");
        }
    }

    private void DrawAdsTab(CharacterConfig config)
    {
        HelpMarker("Per-duty-family ADS handoff.\nDuty name, category, support, and clearance come only from ADS CurrentDuty. FrenRider accepts that snapshot only when ADS catalog metadata is complete and its territory/CFC matches live GameMain; otherwise local duty logic stays active.\nThe handoff delay counts only while the character remains continuously ready: logged in, present, alive, conscious, out of area transitions, and out of cutscenes.\nRuntime ADS ownership is authoritative even after manual Start Inside. FrenRider pauses local duty systems while handoff is pending or ADS owns the run; configured exit takeover remains available after duty completion.");

        if (!config.AdsDutyFamilySettingsMigrated)
        {
            UiGui.TextDisabled(UiText.F("Legacy seed active: {0} at threshold {1}.", UiText.T(config.UseAdsIfAvailable ? "global handoff on" : "global handoff off"), Math.Clamp(config.AdsMaturityThreshold, 0, 3)));
            ImGui.SameLine();
            if (UiGui.SmallButton("Seed family rows from legacy values"))
            {
                config.EnsureAdsDutyFamilySettingsInitialized();
                SaveEditingAccount();
            }
        }

        HelpMarker("Each family has its own enable toggle, maturity threshold, and continuous-ready handoff delay.\n0 = not cleared, 1 = unsync cleared, 2 = duty support cleared, 3 = proven sync clear.\nHandoff delay range: 2-300 seconds.");


        var familyWidth = AdsDutyCategoryCatalog.Entries.Max(entry => MaterialText.Measure(UiText.T(entry.Label)).X
            + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + 4 * MaterialTheme.Metrics.Scale
            + (configManager.IsQuestionableDutyFamilyControlled(config, entry.Category)
                ? MaterialText.Measure("DAD").X + ImGui.GetStyle().ItemSpacing.X : 0));
        var maturityWidth = AdsMaturityOptions.Max(option => MaterialText.Measure(UiText.T(option)).X)
            + ImGui.GetFrameHeight() + 2 * ImGui.GetStyle().FramePadding.X;
        var delayWidth = MaterialText.Measure("300").X + 2 * ImGui.GetStyle().FramePadding.X
            + 2 * (ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X);
        var delayColumnWidth = delayWidth + MaterialText.Measure("s").X + ImGui.GetStyle().ItemSpacing.X + 4 * MaterialTheme.Metrics.Scale;
        var syncWidth = IsDefaultConfigSelected() ? MaterialText.Measure(UiText.T("Sync all")).X + 2 * ImGui.GetStyle().FramePadding.X : 0;
        var minimumWidth = familyWidth + maturityWidth + delayColumnWidth + syncWidth + 12 * MaterialTheme.Metrics.Scale;
        var root = ImGui.GetID("");
        using (MaterialTable.PushControls())
        using (MaterialTable.PushTightRows())
        {
            var tableHeight = ImGui.GetTextLineHeight() + 8 * ImGui.GetFrameHeight()
                + ImGui.GetStyle().ScrollbarSize + 4 * MaterialTheme.Metrics.Scale;
            if (ImGui.BeginTable("##AdsDutyFamilies", IsDefaultConfigSelected() ? 4 : 3,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollX | ImGuiTableFlags.NoSavedSettings,
                new Vector2(0, tableHeight), Math.Max(minimumWidth, ImGui.GetContentRegionAvail().X)))
            {
                try
                {
                    ImGui.TableSetupColumn("Family", ImGuiTableColumnFlags.WidthFixed, familyWidth);
                    ImGui.TableSetupColumn("Maturity", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Ready delay", ImGuiTableColumnFlags.WidthFixed, delayColumnWidth);
                    if (IsDefaultConfigSelected()) ImGui.TableSetupColumn("Sync", ImGuiTableColumnFlags.WidthFixed,
                        MaterialText.Measure(UiText.T("Sync all")).X + 2 * ImGui.GetStyle().FramePadding.X);
                    UiGui.TableHeadersRow();
                    foreach (var entry in AdsDutyCategoryCatalog.Entries)
                    {
                        var controlled = configManager.IsQuestionableDutyFamilyControlled(config, entry.Category);
                        var settings = configManager.GetEffectiveAdsDutyFamilySettings(config, entry.Category);
                        ImGui.TableNextRow();
                        ImGuiP.PushOverrideID(root);
                        try
                        {
                            ImGui.BeginDisabled(controlled);
                            try
                            {
                                ImGui.TableSetColumnIndex(0);
                                var enabled = settings.Enabled;
                                if (UiGui.Checkbox($"{entry.Label}##AdsFamily{entry.Category}", ref enabled))
                                {
                                    config.SetAdsDutyFamilySettings(entry.Category, enabled, settings.MaturityThreshold, settings.HandoffDelaySeconds);
                                    SaveEditingAccount();
                                }
                                if (controlled)
                                {
                                    ImGui.SameLine(); UiGui.TextDisabled("DAD");
                                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                                        UiGui.SetTooltip("Temporarily controlled by DAD");
                                }
                                ImGui.TableSetColumnIndex(1);
                                var threshold = Math.Clamp(settings.MaturityThreshold, 0, AdsMaturityOptions.Length - 1);
                                ImGui.SetNextItemWidth(-1);
                                if (UiGui.Combo($"##AdsFamilyThreshold{entry.Category}", ref threshold, AdsMaturityOptions, AdsMaturityOptions.Length))
                                {
                                    config.SetAdsDutyFamilySettings(entry.Category, enabled, threshold, settings.HandoffDelaySeconds);
                                    SaveEditingAccount();
                                }
                                ImGui.TableSetColumnIndex(2);
                                var handoffDelaySeconds = settings.HandoffDelaySeconds;
                                ImGui.SetNextItemWidth(delayWidth);
                                if (ImGui.InputInt($"##AdsFamilyHandoffDelay{entry.Category}", ref handoffDelaySeconds, 1, 10))
                                {
                                    config.SetAdsDutyFamilySettings(entry.Category, enabled, threshold, handoffDelaySeconds);
                                    SaveEditingAccount();
                                }
                                ImGui.SameLine(); UiGui.TextDisabled("s");
                                if (IsDefaultConfigSelected())
                                {
                                    ImGui.TableSetColumnIndex(3);
                                    DrawDefaultSettingSyncButton($"ADS {entry.Label}", $"AdsFamily{entry.Category}", inline: false);
                                }
                            }
                            finally { ImGui.EndDisabled(); }
                        }
                        finally { ImGui.PopID(); }
                    }
                }
                finally { ImGui.EndTable(); }
            }
        }

        if (UiGui.Button("OPEN ADS LOOT OPTIONS"))
            OpenAdsLootOptions();

        if (plugin.AdsIntegrationService is not null)
        {
            var adsStatus = plugin.AdsIntegrationService.StatusText;
            var adsColor = plugin.AdsIntegrationService.IsControllingDuty
                ? new Vector4(0.35f, 0.9f, 0.35f, 1f)
                : plugin.AdsIntegrationService.IsHandoffPending
                    ? new Vector4(0.95f, 0.8f, 0.3f, 1f)
                    : new Vector4(0.7f, 0.7f, 0.7f, 1f);
            UiGui.TextColored(adsColor, $"ADS Status: {adsStatus}");
            UiGui.TextDisabled(UiText.F($"Authority source: {plugin.AdsIntegrationService.RuntimeOwnershipSource}; readable={plugin.AdsIntegrationService.RuntimeOwnershipReadable}; exit takeover={plugin.AdsIntegrationService.ExitTakeoverActive}"));
        }
    }

    private static void OpenAdsLootOptions()
    {
        try
        {
            if (Plugin.PluginInterface.GetIpcSubscriber<bool>("ADS.ToggleLootUi").InvokeFunc())
                return;

            Plugin.Log.Warning("[FrenRider][ADS] ADS.ToggleLootUi returned false; not falling back to /ads loot.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"[FrenRider][ADS] ADS.ToggleLootUi unavailable: {ex.Message}");
            GameHelpers.SendChatCommand("/ads loot", "[FrenRider][ADS]");
        }
    }

    private void DrawDutyAdsExitTab(CharacterConfig config)
    {

        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("Duty / ADS / Exit");
        MaterialSettings.Columns("##DutyGroups", Math.Max(UiGui.SettingsMinimum("Duty-end delay"), AdsDutyCategoryCatalog.Entries.Max(entry => MaterialText.Measure(UiText.T(entry.Label)).X)
            + AdsMaturityOptions.Max(option => MaterialText.Measure(UiText.T(option)).X)
            + 240 * MaterialTheme.Metrics.Scale + (IsDefaultConfigSelected() ? 100 * MaterialTheme.Metrics.Scale : 0)), () =>
        {
            UiGui.LcarsPanel("##DutySection0", () =>
            {
                UiGui.SettingsSection("ADS Handoff");
                DrawAdsTab(config);
            }, 0);
        }, () =>
        {
            UiGui.LcarsPanel("##DutySection1", () =>
            {
                UiGui.SettingsSection("Dialogs & Invites");
                DrawAutoYesSection(config);
                DrawInviteWhitelistSection(config);
            }, 1);
            UiGui.LcarsPanel("##DutySection2", () =>
            {
                UiGui.SettingsSection("Exit Behavior");
                DrawExitBehaviourSection(config);
            }, 2);
        });
    }

    private void DrawAutomationTab(CharacterConfig config)
    {
        BackfillLegacyFoodSelection(config);
        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("Automation");
        using (MaterialControls.Push(MaterialControlContext.Toolbar))
        {
            var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            for (var section = 0; section < AutomationSections.Length; section++)
            {
                var name = AutomationSections[section];
                var caption = UiText.T(name);
                var width = MaterialText.Measure(caption).X + MaterialControls.Metrics.Padding.X * 2;
                if (section > 0 && ImGui.GetItemRectMax().X + spacing + width <= right)
                    ImGui.SameLine();
                var variant = section == automationSection ? MaterialButtonVariant.Tonal : MaterialButtonVariant.Outlined;
                if (MaterialButton.Draw("##AutomationGroup" + name, caption, variant))
                {
                    automationSection = section;
                    MaterialLcars.Feedback(true);
                    ImGui.SetScrollY(0);
                }
            }
        }

        var title = AutomationSections[automationSection];
        UiGui.LcarsPanel("##AutomationSection" + automationSection, () =>
        {
            switch (automationSection)
            {
                case 0:
                    UiGui.SettingsSection(title, "Loot Type");
                    DrawLootSection(config);
                    DrawEquipmentSection(config, Plugin.ObjectTable?.LocalPlayer?.ClassJob.RowId == JobStoneEquipService.ArcanistClassId);
                    break;
                case 1:
                    UiGui.SettingsSection(title, "Food");
                    DrawFoodSection(config);
                    break;
                case 2:
                    UiGui.SettingsSection(title, "Repair Mode", "Repair City", "Repair At");
                    DrawRepairSection(config);
                    break;
                case 3:
                    UiGui.SettingsSection(title);
                    DrawDesynthesisSection(config);
                    break;
                case 4:
                    UiGui.SettingsSection(title, "Idle Mode", "List Source", "Idle Ticks Before Action");
                    DrawIdleBehaviorSection(config);
                    break;
                case 5:
                    UiGui.SettingsSection(title, "Update Interval");
                    DrawAutoDiscardSection(config);
                    DrawAutorotSection(config);
                    break;
                case 6:
                    UiGui.SettingsSection(title, "Echo Messages");
                    DrawDebugLoggingSection(config);
                    break;
            }
        }, automationSection % 3);
    }

    private void DrawEquipmentSection(CharacterConfig config, bool isArcanist)
    {
        var equipJobStone = config.EquipJobStoneForCurrentClass;
        using (UiGui.SettingRow("Equip job stone for current class"))
        {
            if (UiGui.Checkbox("Equip job stone for current class", ref equipJobStone))
            {
                config.EquipJobStoneForCurrentClass = equipJobStone;
                SaveEditingAccount();
            }
            HelpMarker("While Fren Rider is enabled, equip a matching armoury-chest soul crystal outside duty when the current character is on a level 30+ base class and equipment can be changed safely. The current gearset is updated after the equip is confirmed.");
            DrawDefaultSettingSyncButton("Equip job stone for current class");
        }

        if (!isArcanist) return;

        var preferredJob = config.PreferredArcanistJob == ArcanistJobPreference.Summoner ? 1 : 0;
        using (UiGui.SettingRow("Arcanist job preference"))
        {
            if (UiGui.Combo("Arcanist job preference", ref preferredJob, ArcanistJobOptions, ArcanistJobOptions.Length))
            {
                config.PreferredArcanistJob = (ArcanistJobPreference)preferredJob;
                SaveEditingAccount();
            }
            DrawDefaultSettingSyncButton("Arcanist job preference");
        }
    }

    private void DrawUiAboutTab()
    {
        using (UiText.Font(UiFontRole.PluginName)) UiGui.Text("UI / About");
        UiGui.TextDisabled("Global settings");
        MaterialSettings.Columns("##UiAboutGroups", UiGui.SettingsMinimum("Open XA Slave log tools", "Movable Config Window"), () =>
        {
            DrawUiSettingsSection();
            UiGui.LcarsPanel("##UiAboutSection0", () =>
            {
                UiGui.SettingsSection("Support & Logs");
                supportLog.Draw(Plugin.PluginInterface, key => UiText.T(key),
                    path => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = path, UseShellExecute = true }), ex => Plugin.Log.Error(ex, "Dalamud log export failed."), Plugin.CommandManager);
                ImGui.Spacing();
            }, 0);
        }, () =>
        {
            UiGui.LcarsPanel("##UiAboutSection1", () =>
            {
                UiGui.SettingsSection("About");
                DrawAboutTab();
            }, 1);
        });
    }

    private void DrawLootSection(CharacterConfig config)
    {
        var fulfIdx = Array.IndexOf(LootTypes, config.FulfType);
        if (fulfIdx < 0) fulfIdx = 0;
        using (UiGui.SettingRow("Loot Type"))
        {
            ImGui.SetNextItemWidth(200);
            if (UiGui.Combo("Loot Type", ref fulfIdx, LootTypes, LootTypes.Length))
            {
                config.FulfType = LootTypes[fulfIdx];
                SaveEditingAccount();
            }
            HelpMarker("How loot is handled if LazyLoot is installed.\n'unchanged' = Don't modify loot settings.");
            DrawDefaultSettingSyncButton("Loot Type");
        }
    }

    private void DrawFoodSection(CharacterConfig config)
    {
        var foodId = config.FeedMeItemId;
        var foodName = config.FeedMeItem;
        using (UiGui.SettingRow("Food"))
        {
            if (DrawFoodSearchDropdown("Food", ref foodSearch, ref foodId, ref foodName))
            {
                config.FeedMeItemId = foodId;
                config.FeedMeItem = foodName;
                plugin.AutomationService.InvalidateFoodCache();
                SaveEditingAccount();
            }
            DrawDefaultSettingSyncButton("Food");
        }

        if (config.FeedMeItemId > 0)
        {
            UiGui.Text("  " + UiText.F("Selected: {0} {1} (ID: {2})", config.FeedMeItem, config.FeedMeUseHighQuality ? "[HQ]" : "[NQ]", config.FeedMeItemId));

            var useFoodHq = config.FeedMeUseHighQuality;
            using (UiGui.SettingRow("Use HQ food"))
            {
                if (UiGui.Checkbox("Use HQ food", ref useFoodHq))
                {
                    config.FeedMeUseHighQuality = useFoodHq;
                    plugin.AutomationService.InvalidateFoodCache();
                    SaveEditingAccount();
                }
                DrawDefaultSettingSyncButton("Use HQ food");
            }

            if (UiGui.SmallButton("Clear Food"))
            {
                config.FeedMeItemId = 0;
                config.FeedMeItem = "";
                config.FeedMeUseHighQuality = false;
                foodSearch = "";
                plugin.AutomationService.InvalidateFoodCache();
                SaveEditingAccount();
            }
        }
        else
        {
            UiGui.TextDisabled("  " + UiText.T("No food selected. Food is optional."));
        }

        var feedMeSearch = config.FeedMeSearch;
        using (UiGui.SettingRow("Search for Food if Depleted"))
        {
            if (UiGui.Checkbox("Search for Food if Depleted", ref feedMeSearch))
            {
                config.FeedMeSearch = feedMeSearch;
                SaveEditingAccount();
            }
            HelpMarker("If configured food runs out, search inventory for any food starting from lowest item ID.");
            DrawDefaultSettingSyncButton("Search for Food if Depleted");
        }
    }

    private void BackfillLegacyFoodSelection(CharacterConfig config)
    {
        if (config.FeedMeItemId > 0)
        {
            if (!string.IsNullOrWhiteSpace(config.FeedMeItem)) return;

            var selected = GetFoodItems().FirstOrDefault(item => item.Id == (uint)config.FeedMeItemId);
            if (selected.Id == 0) return;

            config.FeedMeItem = selected.Name;
            plugin.AutomationService.InvalidateFoodCache();
            SaveEditingAccount();
            return;
        }

        if (string.IsNullOrWhiteSpace(config.FeedMeItem)) return;

        var match = GetFoodItems().FirstOrDefault(item =>
            item.Name.Equals(config.FeedMeItem.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match.Id == 0) return;

        config.FeedMeItemId = (int)match.Id;
        config.FeedMeItem = match.Name;
        plugin.AutomationService.InvalidateFoodCache();
        SaveEditingAccount();
    }

    private bool DrawFoodSearchDropdown(string label, ref string search, ref int selectedId, ref string selectedName)
    {
        var changed = false;
        var displayText = selectedId > 0 ? $"{selectedName} ({selectedId})" : UiText.F("Select {0}...", UiText.T(label));

        // Item names are game data; keep the native preview outside authored-message matching.
        var minimumWidth = MathF.Ceiling(Math.Max(80 * AethertekUI.MaterialTheme.Metrics.Scale,
            MaterialText.Measure("00000000").X + 2 * ImGui.GetStyle().FramePadding.X));
        if (UiGui.InSettingRow) { UiGui.SettingLabel(); ImGui.SameLine(); }
        ImGui.SetNextItemWidth(UiGui.InSettingRow ? Math.Max(1, ImGui.GetContentRegionAvail().X) : AethertekUI.MaterialLayout.FitNextItemWidth(400, minimumWidth));
        if (ImGui.BeginCombo($"##{label}Select", displayText))
        {
            ImGui.SetNextItemWidth(380);
            UiGui.InputText($"Search##{label}", ref search, 128);

            ImGui.Separator();

            var maxResults = 20;
            var shown = 0;

            if (!string.IsNullOrWhiteSpace(search) && search.Length >= 2)
            {
                var items = GetFoodItems();
                var searchLower = search.ToLowerInvariant();
                var isNumeric = uint.TryParse(search, out _);

                for (var i = 0; i < items.Count && shown < maxResults; i++)
                {
                    var item = items[i];
                    var match = isNumeric
                        ? item.Id.ToString().Contains(search, StringComparison.Ordinal)
                        : item.Name.ToLowerInvariant().Contains(searchLower);

                    if (!match) continue;
                    shown++;

                    var isSelected = (int)item.Id == selectedId;
                    if (UiGui.Selectable($"{item.Name} ({item.Id})##{label}{i}", isSelected, $"{item.Name} ({item.Id})"))
                    {
                        selectedId = (int)item.Id;
                        selectedName = item.Name;
                        changed = true;
                    }
                }

                if (shown == 0)
                    UiGui.TextDisabled("No results. Try a different search term.");
            }
            else
            {
                UiGui.TextDisabled("Type at least 2 characters to search...");
            }

            ImGui.EndCombo();
        }

        return changed;
    }

    private void DrawRepairSection(CharacterConfig config)
    {
        var repairMode = Math.Clamp(config.Repair, 0, RepairModes.Length - 1);
        using (UiGui.SettingRow("Repair Mode"))
        {
            ImGui.SetNextItemWidth(200);
            if (UiGui.Combo("Repair Mode", ref repairMode, RepairModes, RepairModes.Length))
            {
                config.Repair = repairMode;
                SaveEditingAccount();
            }
            HelpMarker("0 = disabled.\n1 = ADS self repair.\n2 = ADS NPC repair without inn fallback.\n3 = ADS NPC repair only when a mender is within 120y.\n4 = ADS NPC repair near an inn, then enter the inn room.");
            DrawDefaultSettingSyncButton("Repair Mode");
        }

        if (config.Repair is 2 or 4)
        {
            var repairCity = Enum.IsDefined(config.RepairCity) ? (int)config.RepairCity : 0;
            using (UiGui.SettingRow("Repair City"))
            {
                ImGui.SetNextItemWidth(200);
                if (UiGui.Combo("Repair City", ref repairCity, RepairCities, RepairCities.Length))
                {
                    config.RepairCity = (RepairCity)repairCity;
                    SaveEditingAccount();
                }
                DrawDefaultSettingSyncButton("Repair City");
            }
        }

        var tornClothes = Math.Clamp(config.TornClothes, 0, 100);
        using (UiGui.SettingRow("Repair At % Durability"))
        {
            ImGui.SetNextItemWidth(200);
            if (UiGui.InputInt("Repair At % Durability", ref tornClothes))
            {
                config.TornClothes = Math.Clamp(tornClothes, 0, 100);
                SaveEditingAccount();
            }
            HelpMarker("Trigger repair when gear durability falls below this percentage.");
            DrawDefaultSettingSyncButton("Repair At % Durability");
        }
    }

    private void DrawDesynthesisSection(CharacterConfig config)
    {
        var enabled = config.EnableAutoDesynth;
        using (UiGui.SettingRow("Enable Auto Desynth"))
        {
            if (UiGui.Checkbox("Enable Auto Desynth", ref enabled))
            {
                config.EnableAutoDesynth = enabled;
                SaveEditingAccount();
            }
            HelpMarker("After DutyCompleted and duty exit, ask ADS to run configured desynthesis. FrenRider pauses automatic actions until completion or the 180s timeout.");
            DrawDefaultSettingSyncButton("Enable Auto Desynth");
        }

        if (UiGui.Button("OPEN DESYNTH CONFIG"))
        {
            if (!plugin.AdsUtilityIpcService.OpenDesynthConfig(out var failure))
                plugin.ReportToChatAndLog($"Could not open ADS desynthesis config: {failure}", isError: true);
        }

        if (!string.IsNullOrWhiteSpace(plugin.AutomationService.AutoDesynthStatus))
        {
            ImGui.SameLine();
            UiGui.TextWrapped(plugin.AutomationService.AutoDesynthStatus);
        }
    }

    private void DrawIdleBehaviorSection(CharacterConfig config)
    {
        var idleMode = config.IdleActionMode;
        using (UiGui.SettingRow("Idle Mode"))
        {
            ImGui.SetNextItemWidth(200);
            if (UiGui.Combo("Idle Mode", ref idleMode, IdleActionModes, IdleActionModes.Length))
            {
                config.IdleActionMode = idleMode;
                SaveEditingAccount();
            }
            HelpMarker("What to do when idle.\nSpecific Action: execute one command\nAction From List: rotate through a list");
            DrawDefaultSettingSyncButton("Idle Mode");
        }

        if (config.IdleActionMode == 0)
        {
            var idleAction = config.IdleAction;
            using (UiGui.SettingRow("Idle Command"))
            {
                ImGui.SetNextItemWidth(300);
                if (UiGui.InputText("Idle Command", ref idleAction, 64))
                {
                    config.IdleAction = idleAction;
                    SaveEditingAccount();
                }
                HelpMarker("Slash command to execute when idle.\nExamples: /tomescroll, /dance, /snd run scriptname");
                DrawDefaultSettingSyncButton("Idle Command");
            }
        }
        else
        {
            var listMode = config.IdleListMode;
            using (UiGui.SettingRow("List Source"))
            {
                ImGui.SetNextItemWidth(200);
                if (UiGui.Combo("List Source", ref listMode, IdleListModes, IdleListModes.Length))
                {
                    config.IdleListMode = listMode;
                    SaveEditingAccount();
                }
                HelpMarker("Default List: built-in emotes\nCustom List: your own command list");
                DrawDefaultSettingSyncButton("List Source");
            }

            if (config.IdleListMode == 1)
            {
                DrawCustomIdleListEditor(config);
                DrawDefaultSettingSyncButton("Custom Idle List");
            }
        }

        var idleTicks = config.IdleTicksBeforeAction;
        using (UiGui.SettingRow("Idle Ticks Before Action"))
        {
            ImGui.SetNextItemWidth(200);
            if (UiGui.InputInt("Idle Ticks Before Action", ref idleTicks))
            {
                config.IdleTicksBeforeAction = idleTicks;
                SaveEditingAccount();
            }
            HelpMarker("Number of update ticks before idle action triggers.");
            DrawDefaultSettingSyncButton("Idle Ticks Before Action");
        }
    }

    private void DrawAutoDiscardSection(CharacterConfig config)
    {
        var autoDiscard = config.EnableAutoDiscard;
        using (UiGui.SettingRow("Auto Discard (/ays discard)"))
        {
            if (UiGui.Checkbox("Auto Discard (/ays discard)", ref autoDiscard))
            {
                config.EnableAutoDiscard = autoDiscard;
                SaveEditingAccount();
            }
            HelpMarker("Runs /ays discard while mounted and in a safe idle window.\nRequires AutoRetainer plugin.");
            DrawDefaultSettingSyncButton("Auto Discard");
        }
    }

    private void DrawAutorotSection(CharacterConfig config)
    {
        UiGui.TextDisabled("Presets are supplied by GodMod or God Mod Companion.");

        if (UiGui.Button("Apply Selected Preset"))
            plugin.CombatService.ApplyPresetSelection("manual preset selection");
        ImGui.SameLine();
        UiGui.TextColored(new Vector4(0.7f, 0.7f, 0.7f, 1), plugin.AutorotIpcService.LastStatus);
    }

    private void DrawDebugLoggingSection(CharacterConfig config)
    {
        var spamPrinter = config.SpamPrinter;
        using (UiGui.SettingRow("Echo Messages"))
        {
            ImGui.SetNextItemWidth(200);
            if (UiGui.Combo("Echo Messages", ref spamPrinter, OnOff, OnOff.Length))
            {
                config.SpamPrinter = spamPrinter;
                SaveEditingAccount();
            }
            HelpMarker("Print status messages to game chat.\nUseful for debugging but fills chat quickly.");
            DrawDefaultSettingSyncButton("Echo Messages");
        }

        if (config.DebugMode)
        {
            ImGui.Spacing();
            if (UiGui.Button("Test ADS NPC No-Inn Repair"))
                TestAdsNpcNoInnRepair();
        }
    }

    private void TestAdsNpcNoInnRepair()
    {
        if (!plugin.ConfigManager.GetActiveConfig().Enabled)
        {
            plugin.ReportToChatAndLog($"[FrenRider] {UiText.T("Disabled")}. {UiText.T("/fr on - Enable Fren Rider")}", isError: true);
            return;
        }
        if (!plugin.AdsUtilityIpcService.CheckAvailability())
        {
            plugin.ReportToChatAndLog("FrenRider repair test failed: ADS not loaded.", isError: true);
            return;
        }

        if (!GameHelpers.IsInSanctuary())
        {
            plugin.ReportToChatAndLog("FrenRider repair test failed: NPC no-inn repair requires sanctuary.", isError: true);
            return;
        }

        if (plugin.AdsUtilityIpcService.StartRepair("npc-no-inn", out var failure))
        {
            plugin.ReportToChatAndLog("FrenRider repair test accepted: ADS NPC no-inn repair requested.");
            return;
        }

        var detail = string.IsNullOrWhiteSpace(failure)
            ? "ADS did not return a failure reason."
            : failure;
        plugin.ReportToChatAndLog($"FrenRider repair test failed: ADS rejected NPC no-inn repair: {detail}", isError: true);
    }

    private void DrawInviteWhitelistSection(CharacterConfig config)
    {
        UiGui.Text("Trusted inviters");

        HelpMarker("Players in this list will have party invites automatically accepted when you are not in a group.\nNames should omit the @Server part.");
        DrawDefaultSettingSyncButton("Invite Whitelist");

        for (int i = 0; i < config.InviteWhitelist.Count; i++)
        {
            var entry = config.InviteWhitelist[i];
            UiGui.Text(UiText.F($"  {Disp(entry)}"));
            ImGui.SameLine();
            if (UiGui.SmallButton($"X##wlDuty{i}"))
            {
                config.InviteWhitelist.RemoveAt(i);
                SaveEditingAccount();
                break;
            }
        }

        ImGui.SetNextItemWidth(Math.Max(120 * MaterialTheme.Metrics.Scale, ImGui.GetContentRegionAvail().X - MaterialText.Measure(UiText.T("Add")).X - 2 * ImGui.GetStyle().FramePadding.X - ImGui.GetStyle().ItemSpacing.X - 8 * MaterialTheme.Metrics.Scale));
        UiGui.SettingFieldWidth(ImGui.GetContentRegionAvail().X - MaterialText.Measure(UiText.T("Add")).X - 2 * ImGui.GetStyle().FramePadding.X - ImGui.GetStyle().ItemSpacing.X);
        if (UiGui.InputText("##WhitelistAddDuty", ref whitelistInput, 64, ImGuiInputTextFlags.EnterReturnsTrue))
            AddWhitelistEntry(config);

        ImGui.SameLine();
        if (UiGui.SmallButton("Add##WhitelistDuty"))
            AddWhitelistEntry(config);
    }

    private void DrawAutoYesSection(CharacterConfig config)
    {


        var teleportOffer = config.TeleportOfferAutoAccept;
        using (UiGui.SettingRow("Teleport offers"))
        {
            if (UiGui.Checkbox("Teleport offers", ref teleportOffer))
            {
                config.TeleportOfferAutoAccept = teleportOffer;
                SaveEditingAccount();
            }
            HelpMarker("Automatically accept teleport offers.");
            DrawDefaultSettingSyncButton("Teleport offers");
        }

        var partyInvite = config.PartyInviteAutoAccept;
        using (UiGui.SettingRow("Party invites (backup)"))
        {
            if (UiGui.Checkbox("Party invites (backup)", ref partyInvite))
            {
                config.PartyInviteAutoAccept = partyInvite;
                SaveEditingAccount();
            }
            HelpMarker("Backup auto-accept for party invites. Primary invite handling uses the whitelist.");
            DrawDefaultSettingSyncButton("Party invites");
        }
    }

    private void DrawExitBehaviourSection(CharacterConfig config)
    {

        var controlled = configManager.IsQuestionableDutyFamilyControlled(config, AdsDutyCategory.Solo);
        if (!controlled && config.NormalizeExitMethodSelection())
            SaveEditingAccount();
        var exits = configManager.GetEffectiveDutyExitSettings(config);

        if (controlled)
            UiGui.TextDisabled("Temporarily controlled by DAD");
        ImGui.BeginDisabled(controlled);

        using (UiGui.SettingRow("FrenRider Exit method"))
        {
            if (UiGui.RadioButton("FrenRider Exit method", !exits.UseAdsLeaveAfterAdsDuty))
            {
                config.UseAdsLeaveAfterAdsDuty = false;
                if (!config.ExitAfterDutyEnds && !config.LeaveWhenAllLeft)
                    config.ExitAfterDutyEnds = true;
                config.NormalizeExitMethodSelection();
                SaveEditingAccount();
            }
            HelpMarker("Use FrenRider's local Leave Duty flow after the configured duty-end condition.");
            DrawDefaultSettingSyncButton("Exit Method", "FrenRiderExitMethod");
        }
        if (!IsDefaultConfigSelected()) ImGui.SameLine();
        using (UiGui.SettingRow("ADS Exit Method"))
        {
            if (UiGui.RadioButton("ADS Exit Method", exits.UseAdsLeaveAfterAdsDuty))
            {
                config.UseAdsLeaveAfterAdsDuty = true;
                config.ExitAfterDutyEnds = false;
                config.LeaveWhenAllLeft = false;
                SaveEditingAccount();
            }
            HelpMarker("Send /ads leave after the configured duty-end delay. FrenRider does not also run its own Leave Duty flow.");
            DrawDefaultSettingSyncButton("ADS Exit Method", "AdsExitMethod");
        }
        if (!exits.UseAdsLeaveAfterAdsDuty)
        {
            ImGui.Indent(12 * MaterialTheme.Metrics.Scale);
            DrawFrenRiderExitMethodOptions(config);
            ImGui.Unindent(12 * MaterialTheme.Metrics.Scale);
        }

        using (UiGui.SettingRow("Duty-end delay"))
        {
            var exitSeconds = exits.ExitAfterDutySeconds;
            ImGui.SetNextItemWidth(110 * MaterialTheme.Metrics.Scale);
            if (UiGui.InputInt("##exitSecondsDuty", ref exitSeconds))
            {
                config.ExitAfterDutySeconds = Math.Max(1, exitSeconds);
                SaveEditingAccount();
            }
            ImGui.SameLine(); UiGui.TextDisabled("s");
            HelpMarker("seconds after duty ends");
            DrawDefaultSettingSyncButton("Duty-end delay");
        }
        ImGui.EndDisabled();
    }

    private void DrawFrenRiderExitMethodOptions(CharacterConfig config)
    {
        var method = config.ExitAfterDutyEnds
            ? 0
            : config.LeaveWhenAllLeft
                ? 1
                : 2;

        using (UiGui.SettingRow("Exit after N seconds"))
        {
            if (UiGui.RadioButton("Exit after N seconds", method == 0))
            {
                config.UseAdsLeaveAfterAdsDuty = false;
                config.ExitAfterDutyEnds = true;
                config.LeaveWhenAllLeft = false;
                SaveEditingAccount();
            }
            HelpMarker("Automatically leave the duty N seconds after it completes.");
            DrawDefaultSettingSyncButton("Exit Method", "ExitAfterSeconds");
        }

        if (!IsDefaultConfigSelected() && ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X
            + MaterialText.Measure(UiText.T("Leave when all others left")).X + ImGui.GetFrameHeight() + 32 * MaterialTheme.Metrics.Scale
            <= ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X) ImGui.SameLine();
        using (UiGui.SettingRow("Leave when all others left"))
        {
            if (UiGui.RadioButton("Leave when all others left", method == 1))
            {
                config.UseAdsLeaveAfterAdsDuty = false;
                config.ExitAfterDutyEnds = false;
                config.LeaveWhenAllLeft = true;
                SaveEditingAccount();
            }
            HelpMarker("Leave a completed duty once every party member who entered with you has been confirmed to have left.");
            DrawDefaultSettingSyncButton("Exit Method", "LeaveWhenAllLeft");
        }

        if (!IsDefaultConfigSelected() && ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X
            + MaterialText.Measure(UiText.T("No automatic exit")).X + ImGui.GetFrameHeight() + 32 * MaterialTheme.Metrics.Scale
            <= ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X) ImGui.SameLine();
        using (UiGui.SettingRow("No automatic exit"))
        {
            if (UiGui.RadioButton("No automatic exit", method == 2))
            {
                config.UseAdsLeaveAfterAdsDuty = false;
                config.ExitAfterDutyEnds = false;
                config.LeaveWhenAllLeft = false;
                SaveEditingAccount();
            }
            DrawDefaultSettingSyncButton("Exit Method", "NoAutomaticExit");
        }
    }

    private void DrawUiSettingsSection()
    {
        UiGui.LcarsPanel("##UiSettingsSection0", () =>
        {
            UiGui.SettingsSection("Interface");

            var videoNotificationsEnabled = configuration.VideoNotificationsEnabled;
            if (UiGui.Checkbox("Video Notifications", ref videoNotificationsEnabled))
            {
                configuration.VideoNotificationsEnabled = videoNotificationsEnabled;
                configuration.Save();
            }
            ImGui.SameLine();
            HelpMarker("Play videos when Fren Rider is enabled or disabled.\nRequires VLC media player.");

            if (!plugin.VideoPlaybackService.IsVLCAvailable())
            {
                UiGui.TextColored(new Vector4(1.0f, 0.4f, 0.4f, 1.0f), "VLC not found");
                ImGui.SameLine();
                if (UiGui.SmallButton("Download VLC"))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "https://www.videolan.org/vlc/",
                        UseShellExecute = true
                    });
                }
            }

            var movable = configuration.IsConfigWindowMovable;
            if (UiGui.Checkbox("Movable Config Window", ref movable))
            {
                configuration.IsConfigWindowMovable = movable;
                configuration.Save();
            }
        }, 0);

        UiGui.LcarsPanel("##UiSettingsSection1", () =>
        {
            UiGui.SettingsSection("DTR Bar", "DTR Bar Mode", "Enabled Icon", "Disabled Icon");
            var dtrEnabled = configuration.DtrBarEnabled;
            if (UiGui.Checkbox("DTR Bar Enabled", ref dtrEnabled))
            {
                configuration.DtrBarEnabled = dtrEnabled;
                configuration.Save();
            }
            ImGui.SameLine();
            HelpMarker("Show or hide the DTR bar entry.");

            var dtrMode = configuration.DtrBarMode;
            var dtrModes = new[] { "Text Only", "Icon+Text", "Icon Only" };
            using (UiGui.SettingRow("DTR Bar Mode"))
            {
                ImGui.SetNextItemWidth(150);
                if (UiGui.Combo("DTR Bar Mode", ref dtrMode, dtrModes, dtrModes.Length))
                {
                    configuration.DtrBarMode = dtrMode;
                    configuration.Save();
                }

            }

            ImGui.Spacing();
            UiGui.Text("DTR Icons (max 3 characters)");
            ImGui.SameLine();
            if (UiGui.SmallButton("Copy Icon Guide Link"))
            {
                ImGui.SetClipboardText(IconGuideUrl);
                Plugin.Log.Info("Copied icon guide link to clipboard");
            }

            var enabledIcon = configuration.DtrIconEnabled;
            if (DrawIconInputs("Enabled", ref enabledIcon, "\uE03C"))
            {
                configuration.DtrIconEnabled = enabledIcon;
                configuration.Save();
            }

            var disabledIcon = configuration.DtrIconDisabled;
            if (DrawIconInputs("Disabled", ref disabledIcon, "\uE03D"))
            {
                configuration.DtrIconDisabled = disabledIcon;
                configuration.Save();
            }
        }, 1);
    }

    private void AddWhitelistEntry(CharacterConfig config)
    {
        var trimmed = whitelistInput.Trim();
        if (!string.IsNullOrEmpty(trimmed) && !config.InviteWhitelist.Contains(trimmed))
        {
            config.InviteWhitelist.Add(ConfigManager.FixNameCapitalization(trimmed));
            SaveEditingAccount();
        }
        whitelistInput = "";
    }

    private void DrawMiscTab(CharacterConfig config)
    {
        ImGui.Spacing();

        // --- Loot ---
        UiGui.Text("Loot");
        ImGui.Spacing();

        var fulfIdx = Array.IndexOf(LootTypes, config.FulfType);
        if (fulfIdx < 0) fulfIdx = 0;
        ImGui.SetNextItemWidth(200);
        if (UiGui.Combo("Loot Type", ref fulfIdx, LootTypes, LootTypes.Length))
        {
            config.FulfType = LootTypes[fulfIdx];
            SaveEditingAccount();
        }
        ImGui.SameLine();
        HelpMarker("How loot is handled if LazyLoot is installed.\n'unchanged' = Don't modify loot settings.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Food ---
        UiGui.Text("Food");
        ImGui.Spacing();

        var feedMeItem = config.FeedMeItem;
        ImGui.SetNextItemWidth(300);
        if (UiGui.InputText("Food Item Name", ref feedMeItem, 64))
        {
            config.FeedMeItem = feedMeItem;
            SaveEditingAccount();
        }
        ImGui.SameLine();
        HelpMarker("Name of food to auto-consume.\nFull item search from game data planned for a future update.");

        var feedMeSearch = config.FeedMeSearch;
        if (UiGui.Checkbox("Search for Food if Depleted", ref feedMeSearch))
        {
            config.FeedMeSearch = feedMeSearch;
            SaveEditingAccount();
        }
        ImGui.SameLine();
        HelpMarker("If your configured food runs out, search inventory for any food starting from lowest item ID.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Repair ---
        UiGui.Text("Repair");
        ImGui.Spacing();

        DrawRepairSection(config);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        UiGui.Text("Desynthesis");
        ImGui.Spacing();
        DrawDesynthesisSection(config);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Idle Behavior ---
        UiGui.Text("Idle Behavior");
        ImGui.Spacing();

        var idleMode = config.IdleActionMode;
        ImGui.SetNextItemWidth(200);
        if (UiGui.Combo("Idle Mode", ref idleMode, IdleActionModes, IdleActionModes.Length))
        {
            config.IdleActionMode = idleMode;
            SaveEditingAccount();
        }
        ImGui.SameLine();
        HelpMarker("What to do when idle.\nSpecific Action: Execute a single command\nAction From List: Pick randomly from a list");

        if (config.IdleActionMode == 0)
        {
            // Specific action
            var idleAction = config.IdleAction;
            ImGui.SetNextItemWidth(300);
            if (UiGui.InputText("Idle Command", ref idleAction, 64))
            {
                config.IdleAction = idleAction;
                SaveEditingAccount();
            }
            ImGui.SameLine();
            HelpMarker("Slash command to execute when idle.\nExamples: /tomescroll, /dance, /snd run scriptname");
        }
        else
        {
            // Action from list
            var listMode = config.IdleListMode;
            ImGui.SetNextItemWidth(200);
            if (UiGui.Combo("List Source", ref listMode, IdleListModes, IdleListModes.Length))
            {
                config.IdleListMode = listMode;
                SaveEditingAccount();
            }
            ImGui.SameLine();
            HelpMarker("Default List: Built-in emote list\nCustom List: Your own list of commands");

            if (config.IdleListMode == 1)
            {
                DrawCustomIdleListEditor(config);
            }
        }

        var idleTicks = config.IdleTicksBeforeAction;
        ImGui.SetNextItemWidth(200);
        if (UiGui.InputInt("Idle Ticks Before Action", ref idleTicks))
        {
            config.IdleTicksBeforeAction = idleTicks;
            SaveEditingAccount();
        }
        ImGui.SameLine();
        HelpMarker("Number of update ticks before idle action triggers.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Debug ---
        UiGui.Text("Debug / Logging");
        ImGui.Spacing();

        DrawDebugLoggingSection(config);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- UI Settings ---
        UiGui.Text("UI Settings");
        ImGui.Spacing();

        var videoNotificationsEnabled = configuration.VideoNotificationsEnabled;
        if (UiGui.Checkbox("Video Notifications", ref videoNotificationsEnabled))
        {
            configuration.VideoNotificationsEnabled = videoNotificationsEnabled;
            configuration.Save();
        }
        ImGui.SameLine();
        HelpMarker("Play videos when Fren Rider is enabled/disabled.\nRequires VLC media player to be installed.\nVideos are embedded with the plugin distribution.");
        
        // VLC availability warning
        if (!plugin.VideoPlaybackService.IsVLCAvailable())
        {
            ImGui.Spacing();
            UiGui.TextColored(new Vector4(1.0f, 0.4f, 0.4f, 1.0f), "⚠ VLC Not Found");
            ImGui.SameLine();
            
            // Make VLC text clickable
            var vlcColor = new Vector4(0.4f, 0.8f, 1.0f, 1.0f); // Light blue
            UiGui.TextColored(vlcColor, "VLC");
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                UiGui.SetTooltip("Click to download VLC media player");
            }
            if (ImGui.IsItemClicked())
            {
                Process.Start(new ProcessStartInfo 
                { 
                    FileName = "https://www.videolan.org/vlc/", 
                    UseShellExecute = true 
                });
            }
            ImGui.SameLine();
            HelpMarker("VLC media player is required for video notifications.\nClick to download and install VLC.");
        }

        var movable = configuration.IsConfigWindowMovable;
        if (UiGui.Checkbox("Movable Config Window", ref movable))
        {
            configuration.IsConfigWindowMovable = movable;
            configuration.Save();
        }

        var dtrEnabled = configuration.DtrBarEnabled;
        if (UiGui.Checkbox("DTR Bar Enabled", ref dtrEnabled))
        {
            configuration.DtrBarEnabled = dtrEnabled;
            configuration.Save();
        }
        ImGui.SameLine();
        HelpMarker("Show/hide the DTR bar entry (server info bar).");

        var dtrMode = configuration.DtrBarMode;
        var dtrModes = new[] { "Text Only", "Icon+Text", "Icon Only" };
        ImGui.SetNextItemWidth(150);
        if (UiGui.Combo("DTR Bar Mode", ref dtrMode, dtrModes, dtrModes.Length))
        {
            configuration.DtrBarMode = dtrMode;
            configuration.Save();
        }
        ImGui.SameLine();
        HelpMarker("DTR bar display mode:\nText Only: 'FR: On/Off'\nIcon+Text: '● FR'\nIcon Only: '●'");

        ImGui.Spacing();
        UiGui.Text("DTR Icons (max 3 characters)");
        ImGui.SameLine();
        HelpMarker("Customize the glyphs used for enabled/disabled icon modes.");
        ImGui.SameLine();
        if (UiGui.SmallButton("Copy Icon Guide Link"))
        {
            ImGui.SetClipboardText(IconGuideUrl);
            Plugin.Log.Info("Copied icon guide link to clipboard");
        }
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Copies the Lodestone blog link with suggested glyphs");

        var enabledIcon = configuration.DtrIconEnabled;
        if (DrawIconInputs("Enabled", ref enabledIcon, "\uE03C"))
        {
            configuration.DtrIconEnabled = enabledIcon;
            configuration.Save();
        }

        var disabledIcon = configuration.DtrIconDisabled;
        if (DrawIconInputs("Disabled", ref disabledIcon, "\uE03D"))
        {
            configuration.DtrIconDisabled = disabledIcon;
            configuration.Save();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Invite Whitelist ---
        UiGui.Text("Invite Whitelist");
        ImGui.SameLine();
        HelpMarker("Players in this list will have their party invites automatically accepted when you're not in a group.\nWhen you join a party via whitelist invite, the inviter will automatically be set as your Fren.\nEnter names without the @Server part.");
        ImGui.Spacing();

        for (int i = 0; i < config.InviteWhitelist.Count; i++)
        {
            var entry = config.InviteWhitelist[i];
            UiGui.Text(UiText.F($"  {Disp(entry)}"));
            ImGui.SameLine();
            if (UiGui.SmallButton($"X##wl{i}"))
            {
                config.InviteWhitelist.RemoveAt(i);
                SaveEditingAccount();
                break;
            }
        }

        ImGui.SetNextItemWidth(200);
        if (UiGui.InputText("##WhitelistAdd", ref whitelistInput, 64, ImGuiInputTextFlags.EnterReturnsTrue))
        {
            var trimmed = whitelistInput.Trim();
            if (!string.IsNullOrEmpty(trimmed) && !config.InviteWhitelist.Contains(trimmed))
            {
                config.InviteWhitelist.Add(ConfigManager.FixNameCapitalization(trimmed));
                SaveEditingAccount();
            }
            whitelistInput = "";
        }
        ImGui.SameLine();
        if (UiGui.SmallButton("Add"))
        {
            var trimmed = whitelistInput.Trim();
            if (!string.IsNullOrEmpty(trimmed) && !config.InviteWhitelist.Contains(trimmed))
            {
                config.InviteWhitelist.Add(ConfigManager.FixNameCapitalization(trimmed));
                SaveEditingAccount();
            }
            whitelistInput = "";
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Auto-Yes Dialogs ---
        UiGui.Text("Auto-Yes Dialogs");
        ImGui.SameLine();
        HelpMarker("Automatically click Yes on specific dialog types when FrenRider is enabled.\nWorks alongside YesAlready - FrenRider pauses YesAlready and handles these dialogs itself.");
        ImGui.Spacing();

        // Teleport offers
        var teleportOffer = config.TeleportOfferAutoAccept;
        if (UiGui.Checkbox("Teleport offers", ref teleportOffer))
        {
            config.TeleportOfferAutoAccept = teleportOffer;
            SaveEditingAccount();
        }
        ImGui.SameLine();
        HelpMarker("Automatically accept teleport offers (e.g., Return, Teleport to).\nNote: Party invites are handled by the whitelist system below.");

        // Party invites (backup to whitelist)
        var partyInvite = config.PartyInviteAutoAccept;
        if (UiGui.Checkbox("Party invites (backup)", ref partyInvite))
        {
            config.PartyInviteAutoAccept = partyInvite;
            SaveEditingAccount();
        }
        ImGui.SameLine();
        HelpMarker("Backup auto-accept for party invites.\nPrimary invite handling uses the whitelist system above.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Exit Behaviour ---
        UiGui.Text("Exit Behaviour");
        ImGui.Spacing();
        DrawExitBehaviourSection(config);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // --- Autorot IPC ---
        UiGui.Text("Autorot Presets");
        ImGui.Spacing();

        UiGui.TextDisabled("Presets are supplied by GodMod or God Mod Companion.");

        if (UiGui.Button("Apply Selected Preset"))
        {
            plugin.CombatService.ApplyPresetSelection("manual preset selection");
        }
        ImGui.SameLine();
        UiGui.TextColored(new Vector4(0.7f, 0.7f, 0.7f, 1), plugin.AutorotIpcService.LastStatus);
    }

    private void DrawCustomIdleListEditor(CharacterConfig config)
    {
        if (config.EnsureCustomIdleListSeeded())
            SaveEditingAccount();

        ImGui.Spacing();
        if (UiGui.SmallButton("[+]##IdleCustomAdd"))
        {
            var commands = CharacterConfig.CloneCustomIdleList(config.CustomIdleList)
                .Concat(new[] { CharacterConfig.DefaultCustomIdleCommand })
                .ToArray();
            config.CustomIdleList = commands;
            SaveEditingAccount();
        }
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Add command");

        var list = CharacterConfig.CloneCustomIdleList(config.CustomIdleList);
        for (var i = 0; i < list.Length; i++)
        {
            ImGui.PushID($"IdleCustom{i}");

            var canRemove = list.Length > 1;
            if (!canRemove)
                ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.5f);

            var removeClicked = UiGui.SmallButton("[-]") && canRemove;
            if (!canRemove)
                ImGui.PopStyleVar();
            if (ImGui.IsItemHovered())
                UiGui.SetTooltip(canRemove ? "Remove command" : "At least one command required");

            if (removeClicked)
            {
                config.CustomIdleList = list
                    .Where((_, index) => index != i)
                    .DefaultIfEmpty(CharacterConfig.DefaultCustomIdleCommand)
                    .ToArray();
                SaveEditingAccount();
                ImGui.PopID();
                break;
            }

            ImGui.SameLine();
            var command = list[i] ?? "";
            ImGui.SetNextItemWidth(Math.Max(200f, ImGui.GetContentRegionAvail().X));
            if (UiGui.InputText("##IdleCustomCommand", ref command, 256))
            {
                list[i] = command;
                config.CustomIdleList = list;
                SaveEditingAccount();
            }

            ImGui.PopID();
        }
    }

    private void DrawAboutTab()
    {

        UiGui.TextColored(AethertekUI.MaterialTheme.Current.Colors.Primary, "Fren Rider");
        UiGui.TextWrapped("A Dalamud plugin for FFXIV multiplayer follow/combat automation.");

        UiGui.SettingsSection("Commands");
        if (ImGui.BeginTable("##CommandReference", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
        {
            try
            {
                ImGui.TableSetupColumn("Command", ImGuiTableColumnFlags.WidthFixed,
                    MaterialText.Measure("/fr settings or /fr s").X + 12 * MaterialTheme.Metrics.Scale);
                ImGui.TableSetupColumn("Description", ImGuiTableColumnFlags.WidthStretch);
                foreach (var command in new[] { "/frenrider - Open main window", "/fr - Open main window (alias)",
                    "/fr on - Enable Fren Rider", "/fr off - Disable Fren Rider", "/fr settings or /fr s - Toggle settings",
                    "/fr mini or /fr m - Toggle MAGIA mini window", "/fr debug - Toggle debug controls" })
                {
                    var text = UiText.T(command).Split(" - ", 2, StringSplitOptions.None);
                    ImGui.TableNextRow(); ImGui.TableNextColumn(); UiGui.Text(text[0]);
                    ImGui.TableNextColumn(); if (text.Length > 1) UiGui.TextWrapped(text[1]);
                }
            }
            finally { ImGui.EndTable(); }
        }
        UiGui.SettingsSection("Dependencies");
        UiGui.TextColored(UiHelpers.Yellow, "Required Dependencies:");
        UiGui.Text("vnavmesh - Navigation and pathfinding");
        UiGui.TextColored(UiHelpers.Green, "Optional Plugins:");
        foreach (var dependency in new[] { "God Mod Companion (GMC)", "Visland - Alternative navigation (if vnavmesh unavailable)",
            "BossMod / BossModReborn - Combat AI and following", "Rotation Solver Reborn - Combat rotation automation",
            "WRATH - Combat rotation automation", "Daedalus - Combat rotation automation",
            "Questionable - Quest automation integration", "Automaton (CBT) by Croizat - Enhanced duty start/end, auto-leave" })
            UiGui.TextWrapped(dependency);
        UiGui.SettingsSection("Links");
        const string daedalusRepoUrl = "https://raw.githubusercontent.com/ofnature/Daedalus/main/repo.json";
        if (UiGui.Button("Daedalus repository")) ImGui.SetClipboardText(daedalusRepoUrl);
        if (ImGui.IsItemHovered()) UiGui.SetTooltip("Click to copy Daedalus repository URL");
        if (UiGui.Button("Multiplayer Guide"))
            ImGui.SetClipboardText("https://github.com/McVaxius/dhogsbreakfeast/tree/main/Dungeons%20and%20Multiboxing/Multiplayer%20Guide");
        if (ImGui.IsItemHovered()) UiGui.SetTooltip("Click to copy URL to clipboard");

        UiGui.TextColored(new Vector4(0.5f, 0.5f, 0.5f, 1), "Made by McVaxius");
    }

    private void DrawRemoteProfileBanner(RemoteProfileRow remote)
    {
        using var style = new MaterialStyleScope();
        style.Color(ImGuiCol.ChildBg, FrenRiderPresentation.BackgroundFill(new Vector4(0.18f, 0.08f, 0.24f, 0.75f)));
        var padding = ImGui.GetStyle().WindowPadding;
        var contentWidth = Math.Max(1, ImGui.GetContentRegionAvail().X - padding.X * 2);
        var textRows = new[] { UiText.T("REMOTE DAD PROFILE"),
            UiText.T("This row is separate from local characters and can never become the active-character profile."),
            UiText.T("Display label"), UiText.F($"Owner: {Disp(remote.OwnerId)}"),
            UiText.F($"Island: {Disp(remote.IslandId)}"), UiText.F($"Opaque character: {Disp(remote.CharacterId)}"),
            UiText.F($"Row ID: {remote.RowId}") };
        var controlsHeight = new[] { remote.DisplayLabel, UiText.T("Enabled when transferred") }
            .Sum(text => Math.Max(ImGui.GetFrameHeight(), MaterialText.Measure(text).Y + ImGui.GetStyle().FramePadding.Y * 2));
        var height = textRows.Sum(text => Math.Max(ImGui.GetTextLineHeight(), MaterialText.Measure(text, false, contentWidth).Y))
            + controlsHeight + ImGui.GetStyle().ItemSpacing.Y * 8 + padding.Y * 2;
        var visible = ImGui.BeginChild("RemoteProfileIdentity", new Vector2(0, MathF.Ceiling(height)), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        try
        {
            if (!visible) return;
            UiGui.TextColored(new Vector4(0.95f, 0.65f, 1f, 1f), "REMOTE DAD PROFILE");
            UiGui.TextWrapped("This row is separate from local characters and can never become the active-character profile.");

            var displayLabel = remote.DisplayLabel;
            ImGui.SetNextItemWidth(Math.Min(320 * MaterialTheme.Metrics.Scale, ImGui.GetContentRegionAvail().X));
            if (UiGui.InputText("Display label", ref displayLabel, 256))
            {
                remote.DisplayLabel = displayLabel;
                SaveEditingAccount();
            }

            UiGui.TextDisabled(UiText.F($"Owner: {Disp(remote.OwnerId)}"));
            UiGui.TextDisabled(UiText.F($"Island: {Disp(remote.IslandId)}"));
            UiGui.TextDisabled(UiText.F($"Opaque character: {Disp(remote.CharacterId)}"));
            UiGui.TextDisabled(UiText.F($"Row ID: {remote.RowId}"));

            var enabled = remote.Config.Enabled;
            if (UiGui.Checkbox("Enabled when transferred", ref enabled))
            {
                remote.Config.Enabled = enabled;
                SaveEditingAccount();
            }
        }
        finally { ImGui.EndChild(); }
        ImGui.Spacing();
    }

    // --- Helpers ---

    /// <summary>Display a name, applying Krangle if enabled.</summary>
    private string Disp(string name)
    {
        return configuration.KrangleEnabled ? KrangleService.KrangleName(name) : name;
    }

    private string GetCurrentCharacterKey()
        => editingAccountId == configManager.CurrentAccountId ? configManager.ActiveCharacterKey : "";

    private bool DrawIconInputs(string label, ref string value, string fallback)
    {
        using var row = UiGui.SettingRow($"{label} Icon");
        var updated = false;
        var glyph = value;
        ImGui.SetNextItemWidth(70 * MaterialTheme.Metrics.Scale);
        if (UiGui.InputText($"{label} Icon", ref glyph, 8))
        {
            value = SanitizeIconInput(glyph, fallback);
            updated = true;
        }
        ImGui.SameLine(); UiGui.TextDisabled("Code");
        var code = FormatIconCode(value);
        ImGui.SetNextItemWidth(140 * MaterialTheme.Metrics.Scale);
        if (UiGui.InputText($"{label} Icon Code", ref code, 64))
        {
            var parsed = ParseIconCode(code, value);
            value = SanitizeIconInput(parsed, fallback);
            updated = true;
        }
        HelpMarker(UiText.F($"Shown when Fren Rider is {label.ToLowerInvariant()}"));
        return updated;
    }

    private static string SanitizeIconInput(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        var trimmed = value.Trim();
        return trimmed.Length > 3 ? trimmed.Substring(0, 3) : trimmed;
    }

    private static string FormatIconCode(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var sb = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append("\\u");
            sb.Append(rune.Value.ToString("X4", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static string ParseIconCode(string input, string fallback)
    {
        if (string.IsNullOrWhiteSpace(input))
            return fallback;

        var parts = input.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            if (sb.Length >= 3) break;

            var token = part.Trim();
            if (token.StartsWith("\\u", StringComparison.OrdinalIgnoreCase))
                token = token[2..];
            else if (token.StartsWith("u", StringComparison.OrdinalIgnoreCase))
                token = token[1..];
            else if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                token = token[2..];

            if (int.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var codepoint))
            {
                sb.Append(char.ConvertFromUtf32(codepoint));
            }
        }

        return sb.Length == 0 ? fallback : sb.ToString();
    }

    private const string IconGuideUrl = "https://na.finalfantasyxiv.com/lodestone/character/22423564/blog/4393835";

    private CharacterConfig GetEditingConfig()
    {
        if (GetEditingRemoteProfile() is { } remote) return remote.Config;
        editingRemoteRowId = "";
        if (configManager.GetCurrentAccount(editingAccountId) is { } account
            && !string.IsNullOrEmpty(editingCharacterKey) && !account.Characters.ContainsKey(editingCharacterKey))
            editingCharacterKey = "";
        return configManager.GetCurrentCharacterConfig(editingCharacterKey, editingAccountId);
    }

    private void SaveEditingAccount() => configManager.SaveEditingAccount(editingAccountId);

    private void SyncFrenNameInput()
    {
        var config = GetEditingConfig();
        frenNameInput = config.FrenName;
    }

    private RemoteProfileRow? GetEditingRemoteProfile()
        => string.IsNullOrWhiteSpace(editingRemoteRowId)
            ? null
            : configManager.GetRemoteProfile(editingRemoteRowId, editingAccountId);

    private static string GetRemoteDisplayLabel(RemoteProfileRow remote)
        => string.IsNullOrWhiteSpace(remote.DisplayLabel)
            ? remote.CharacterId
            : remote.DisplayLabel;

    private void SyncEditingSelectionWithActiveCharacter()
    {
        var activeAccountId = configManager.CurrentAccountId;
        var activeCharacterKey = configManager.ActiveCharacterKey;
        if (string.Equals(observedActiveAccountId, activeAccountId, StringComparison.Ordinal)
            && string.Equals(observedActiveCharacterKey, activeCharacterKey, StringComparison.Ordinal))
        {
            return;
        }

        observedActiveAccountId = activeAccountId;
        observedActiveCharacterKey = activeCharacterKey;
        // Logout retains the selected saved editor target; it never activates it.
        if (!string.IsNullOrEmpty(activeCharacterKey))
        {
            editingAccountId = activeAccountId;
            editingCharacterKey = activeCharacterKey;
            editingRemoteRowId = "";
        }
        SyncFrenNameInput();
    }

    private bool IsDefaultConfigSelected()
        => string.IsNullOrEmpty(editingRemoteRowId) && string.IsNullOrEmpty(editingCharacterKey);

    private string GetCurrentTabDisplayName()
        => currentTab == "Duty" ? "Duty / ADS / Exit" : currentTab;

    private void DrawDefaultSettingSyncButton(string label, string? idSuffix = null, bool inline = true)
    {
        if (!IsDefaultConfigSelected())
            return;

        if (inline && ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + MaterialText.Measure(UiText.T("Sync all")).X
            + 2 * ImGui.GetStyle().FramePadding.X <= ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X)
            ImGui.SameLine();
        var buttonId = idSuffix ?? label;
        if (UiGui.SmallButton($"Sync all##DefaultSync{buttonId}"))
            ReportDefaultSync(label, configManager.ApplyDefaultSettingToAllCharacters(label, accountId: editingAccountId));

        if (ImGui.IsItemHovered())
            UiGui.SetTooltip(UiText.F("Copy '{0}' from DEFAULT CONFIG to every character profile in this account.", UiText.T(label)));
    }

    private void DrawAllFrenRiderButton(bool enabled)
    {
        if (enabled) ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, enabled
            ? new Vector4(0.1f, 0.45f, 0.15f, 1f)
            : new Vector4(0.6f, 0.1f, 0.1f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, enabled
            ? new Vector4(0.15f, 0.6f, 0.2f, 1f)
            : new Vector4(0.8f, 0.15f, 0.15f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, enabled
            ? new Vector4(0.1f, 0.35f, 0.1f, 1f)
            : new Vector4(0.45f, 0.05f, 0.05f, 1f));
        if (UiGui.SmallButton(enabled ? "All FR on" : "All FR off"))
            ReportDefaultSync(enabled ? "All FR on" : "All FR off", configManager.SetAllFrenRiderEnabled(enabled, editingAccountId));
        ImGui.PopStyleColor(3);
        if (ImGui.IsItemHovered())
            UiGui.SetTooltip("Set DEFAULT CONFIG and every local character in this account, including the active temporary profile.");
    }

    private void ReportDefaultSync(string scope, int count)
    {
        if (count <= 0)
        {
            plugin.ReportToChatAndLog($"FrenRider DEFAULT sync found no character profiles for {scope}.");
            return;
        }

        var profileWord = count == 1 ? "profile" : "profiles";
        plugin.ReportToChatAndLog($"FrenRider DEFAULT synced {scope} to {count} character {profileWord}.");
    }

    private static void HelpMarker(string desc)
    {
        if (!UiGui.SettingColumn(2)) ImGui.SameLine();
        UiGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 20.0f);
            UiGui.TextUnformatted(desc);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
    }
}
