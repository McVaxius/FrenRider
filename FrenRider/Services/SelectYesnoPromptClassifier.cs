using System;
using System.Text.RegularExpressions;

namespace FrenRider.Services;

public enum SelectYesnoPromptKind
{
    Unknown,
    Teleport,
    DeathReturn,
    Raise,
    Party,
    Misc,
}

public static class SelectYesnoPromptClassifier
{
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    internal static readonly Regex NamedPartyInviteRegex = new(@"\bjoin\s+(?<name>.+?)'?s\s+party\?|^确定要加入(?<name>.+?)的小队吗？$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ReturnToDestinationRegex = new(@"^Return\s+to\s+.+\?", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ReturnHomeRegex = new(@"^Return\s+Home\?", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Simplified Chinese Addon row 1800, with the destination substituted by the game.
    private static readonly Regex ChineseTeleportOfferRegex = new("^要接受前往“[^”]+”的传送邀请吗？$", RegexOptions.Compiled);
    // CN Addon rows 111, 113, 118 and 197. Match the full localized prompt.
    private static readonly Regex ChineseDeathReturnRegex = new(@"^(?:陷入无法战斗状态。 要传送到返回点吗？ 当前返回点：.+|确定要回到“[^”]+”的开始地点吗？)$", RegexOptions.Compiled);
    private static readonly Regex ChineseRebirthRegex = new(@"^接受.+发动的“完全复活”吗？$", RegexOptions.Compiled);

    public static SelectYesnoPromptKind Classify(string prompt) => Classify(prompt, null);

    internal static SelectYesnoPromptKind Classify(string prompt, Func<uint, string?>? nativePrompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return SelectYesnoPromptKind.Unknown;

        var text = Normalize(prompt);

        if (IsPartyPrompt(text) || MatchField(text, nativePrompt?.Invoke(120), out _))
            return SelectYesnoPromptKind.Party;

        if (IsRaisePrompt(text) || text == nativePrompt?.Invoke(112)
            || MatchField(text, nativePrompt?.Invoke(113), out _) || MatchField(text, nativePrompt?.Invoke(3787), out _))
            return SelectYesnoPromptKind.Raise;

        if (IsTeleportPrompt(text) || MatchField(text, nativePrompt?.Invoke(1800), out _))
            return SelectYesnoPromptKind.Teleport;

        if (IsKnownMiscPrompt(text) || text == nativePrompt?.Invoke(102631))
            return SelectYesnoPromptKind.Misc;

        if (IsDeathReturnPrompt(text) || MatchField(text, nativePrompt?.Invoke(111), out _)
            || MatchField(text, nativePrompt?.Invoke(118), out _) || MatchField(text, nativePrompt?.Invoke(197), out _))
            return SelectYesnoPromptKind.DeathReturn;

        return SelectYesnoPromptKind.Unknown;
    }

    private static string Normalize(string prompt)
        => WhitespaceRegex.Replace(prompt.Trim(), " ");

    internal static string? InviterName(string prompt, string? nativePrompt)
    {
        var match = NamedPartyInviteRegex.Match(prompt.Trim());
        return match.Success ? match.Groups["name"].Value
            : MatchField(Normalize(prompt), nativePrompt, out var name) ? name : null;
    }

    private static bool MatchField(string text, string? macro, out string value)
    {
        value = "";
        if (macro == null) return false;
        // These Addon rows have one player or destination field. The localized
        // text around it comes from the client, including community text patches.
        var template = macro.Replace("<br>", " ", StringComparison.Ordinal);
        var start = template.IndexOf('<');
        var end = template.LastIndexOf('>');
        if (start < 0 || end <= start) return false;
        var depth = 0;
        for (var index = start; index <= end; ++index)
        {
            if (template[index] == '<') ++depth;
            else if (template[index] == '>' && --depth == 0 && index != end) return false;
        }
        if (depth != 0) return false;
        var prefix = WhitespaceRegex.Replace(template[..start], " ").TrimStart();
        var suffix = WhitespaceRegex.Replace(template[(end + 1)..], " ").TrimEnd();
        if (prefix.Length + suffix.Length < 6 || text.Length <= prefix.Length + suffix.Length
            || !text.StartsWith(prefix, StringComparison.Ordinal) || !text.EndsWith(suffix, StringComparison.Ordinal)) return false;
        value = text[prefix.Length..^suffix.Length].Trim();
        return value.Length != 0;
    }

    private static bool IsPartyPrompt(string text)
        => text.Contains("Would you like to join the party", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Join the party", StringComparison.OrdinalIgnoreCase)
            || NamedPartyInviteRegex.IsMatch(text);

    private static bool IsRaisePrompt(string text)
        => text.Contains("Would you like to be raised", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Accept Raise", StringComparison.OrdinalIgnoreCase)
            || text == "接受复活吗？" || ChineseRebirthRegex.IsMatch(text);

    private static bool IsTeleportPrompt(string text)
        => text.Contains("Accept Teleport to", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Accept Teleport", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Would you like to teleport", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Teleport to the", StringComparison.OrdinalIgnoreCase)
            || ChineseTeleportOfferRegex.IsMatch(text);

    private static bool IsKnownMiscPrompt(string text)
        => text.Contains("Use the teleporter", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Return to the levemete", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Return to a levemete", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Duty calls", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Are you interested", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Move immediately to sealed area", StringComparison.OrdinalIgnoreCase);

    private static bool IsDeathReturnPrompt(string text)
    {
        if (ChineseDeathReturnRegex.IsMatch(text))
            return true;

        if (!text.Contains("Return", StringComparison.OrdinalIgnoreCase))
            return false;

        if (text.Contains("levemete", StringComparison.OrdinalIgnoreCase))
            return false;

        return Regex.IsMatch(text, @"^Return to the starting point(?: of .+)?\?$", RegexOptions.IgnoreCase)
            || text.Contains("home point", StringComparison.OrdinalIgnoreCase)
            || text.Contains("return to your", StringComparison.OrdinalIgnoreCase)
            || text.Contains("return to the aetheryte", StringComparison.OrdinalIgnoreCase)
            || text.Contains("return to an aetheryte", StringComparison.OrdinalIgnoreCase)
            || ReturnToDestinationRegex.IsMatch(text)
            || ReturnHomeRegex.IsMatch(text);
    }
}
