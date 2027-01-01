using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using FrenRider.Models;

namespace FrenRider.Windows;

internal static class GmcAggroControls
{
    private static readonly Version MinimumGmcVersion = new(4, 1, 1, 14);
    private static readonly (string Label, string Help)[] Choices =
    [
        ("Use GMC setting", "Use the matching aggro setting in GMC."),
        ("Auto", "Fights enemies attacking you or your party. Also pulls eligible enemies in supported combat duties."),
        ("All eligible", "Can pull any eligible enemy."),
        ("Engaged", "Fights back when an enemy attacks you or a party member. Continues your party's active fights in duties."),
        ("Solo in duty", "Can pull eligible enemies while alone in a duty. Otherwise engages enemies that already have a target."),
        ("Solo", "Can pull eligible enemies while alone. In a party, engages enemies that already have a target."),
        ("Smart solo", "Pulls the nearest eligible enemy when alone and clear of nearby combat. Otherwise engages enemies that already have a target."),
    ];
    private static readonly string[] Labels = Choices.Select(choice => choice.Label).ToArray();

    private static IExposedPlugin? InstalledGmc => Plugin.PluginInterface?.InstalledPlugins?.FirstOrDefault(plugin =>
        string.Equals(plugin.InternalName, "BMRVariantLoader", StringComparison.Ordinal));

    internal static bool IsInstalled => InstalledGmc != null;

    internal static bool Draw(CharacterConfig config)
    {
        if (InstalledGmc?.Version is { } installed && installed < MinimumGmcVersion)
            UiGui.TextWrapped("Update GMC to 4.1.1.14 or later to apply these character settings.");

        var inside = config.GmcAggroInDuty;
        var outside = config.GmcAggroOutsideDuty;
        var changed = DrawMode("Aggro outside duty", ref outside);
        changed |= DrawMode("Aggro in duty", ref inside);
        if (changed)
        {
            config.GmcAggroOutsideDuty = outside;
            config.GmcAggroInDuty = inside;
        }
        return changed;
    }

    private static bool DrawMode(string label, ref GmcAggroMode mode)
    {
        var selected = Enum.IsDefined(mode) ? (int)mode + 1 : 0;
        using var row = UiGui.SettingRow(label);
        ImGui.SetNextItemWidth(UiHelpers.Scale(165));
        var changed = UiGui.Combo(label, ref selected, Labels, Labels.Length);
        if (ImGui.IsItemHovered()) UiGui.SetTooltip(Choices[selected].Help);
        if (changed) mode = (GmcAggroMode)(selected - 1);
        return changed;
    }
}
