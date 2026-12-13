using Base.Core;

namespace Nas.Wake;

/// <summary>What a caller says about a lease is checked once, here: short, no control character, minutes in a sane span. The history keeps these words, so they must be harmless there too.</summary>
public static class LeaseInput
{
    public const int MaxReason = 200, MaxPerson = 80, MaxMinutes = 1440;

    public static Error? Check(string person, string reason, int? minutes)
    {
        if (person.Length > MaxPerson || person.Any(char.IsControl)) return Error.Invalid("invalid", "person: at most 80 characters, no control character.");
        if (reason.Length > MaxReason || reason.Any(char.IsControl)) return Error.Invalid("invalid", "reason: at most 200 characters, no control character.");
        if (minutes is < 1 or > MaxMinutes) return Error.Invalid("invalid", "minutes: 1 to 1440.");
        return null;
    }

    /// <summary>The name a connected app gave itself, as the key of its row in <c>rules</c> (lower case, letters, digits, dash); anything else is "?", which has no rule and so is not allowed.</summary>
    public static string AppKey(string name)
    {
        var t = name.Trim().ToLowerInvariant();
        return t.Length is >= 1 and <= 31 && char.IsAsciiLetterLower(t[0]) && t.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') ? t : "?";
    }
}
