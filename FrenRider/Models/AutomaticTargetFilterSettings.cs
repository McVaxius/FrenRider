using System;

namespace FrenRider.Models;

public enum AutomaticTargetFilterMode
{
    Inherit,
    Off,
    Custom,
}

public readonly record struct AutomaticTargetFilterSettings(
    bool Enabled,
    float MaximumRange,
    bool RequireLineOfSight,
    bool ExcludeFateCreatures)
{
    public const float DefaultMaximumRange = 30f;

    public AutomaticTargetFilterSettings() : this(false, DefaultMaximumRange, false, false)
    {
    }

    internal AutomaticTargetFilterSettings Normalize()
        => float.IsFinite(MaximumRange) && MaximumRange > 0
            ? this
            : this with { MaximumRange = DefaultMaximumRange };
}
