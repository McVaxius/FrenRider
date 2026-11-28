using FrenRider.Models;

namespace FrenRider.Windows;

internal static class AutomaticTargetFilterUi
{
    internal static void DrawAvailability(bool enabled, bool available)
    {
        if (enabled && !available)
            UiGui.TextDisabled("Requires BossMod AI Off and a compatible rotation preset managed by FrenRider.");
    }

    internal static AutomaticTargetFilterSettings DrawFields(AutomaticTargetFilterSettings settings)
    {
        UiGui.ResetSettingsAlignment();
        var range = settings.MaximumRange;
        using (UiGui.SettingRow("Maximum target range (yalms)"))
        {
            UiGui.SettingFieldWidth(UiHelpers.Scale(112));
            if (UiGui.InputFloat("Maximum target range (yalms)", ref range, format: "%.1f") && float.IsFinite(range) && range > 0)
                settings = settings with { MaximumRange = range };
        }

        var lineOfSight = settings.RequireLineOfSight;
        if (UiGui.Checkbox("Require line of sight", ref lineOfSight))
            settings = settings with { RequireLineOfSight = lineOfSight };

        var excludeFateCreatures = settings.ExcludeFateCreatures;
        if (UiGui.Checkbox("Exclude FATE creatures", ref excludeFateCreatures))
            settings = settings with { ExcludeFateCreatures = excludeFateCreatures };

        return settings;
    }
}
