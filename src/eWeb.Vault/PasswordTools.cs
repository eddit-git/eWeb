using System.Security.Cryptography;
using eWeb.Core;

namespace eWeb.Vault;

public sealed record PasswordRecipe(int Length, bool HasDigits, bool HasSymbols, bool AvoidsLookAlikes)
{
    public static PasswordRecipe From(ISettingsService settings) => new(settings.Get(BrowserSettings.GeneratedLength),
        settings.Get(BrowserSettings.GeneratedDigits), settings.Get(BrowserSettings.GeneratedSymbols), settings.Get(BrowserSettings.GeneratedReadable));
}

/// <param name="Score">From 0, guessed at once, to 4, very hard to guess.</param>
public sealed record PasswordStrength(int Score, string Label, string Advice);

public static class PasswordTools
{
    private const string LookAlikes = "Il1O0o5S2Z8B|";
    private const string Lower = "abcdefghijklmnopqrstuvwxyz";
    private const string Digits = "0123456789";
    private const string Symbols = "!#$%&*+-=?@_";

    // The library's patterns take long to match against very long texts, and nothing changes after this length.
    private const int MaxJudged = 100;

    /// <summary>Every kind of character appears at least once, because many sites insist on it.</summary>
    public static string Generate(PasswordRecipe recipe)
    {
        string[] sets = [Lower, Lower.ToUpperInvariant(), .. recipe.HasDigits ? [Digits] : Array.Empty<string>(), .. recipe.HasSymbols ? [Symbols] : Array.Empty<string>()];
        if (recipe.AvoidsLookAlikes) sets = [.. sets.Select(s => string.Concat(s.Except(LookAlikes)))];
        var length = Math.Max(recipe.Length, sets.Length);
        var all = string.Concat(sets);
        char[] result = [.. sets.Select(s => s[RandomNumberGenerator.GetInt32(s.Length)]), .. RandomNumberGenerator.GetItems<char>(all, length - sets.Length)];
        RandomNumberGenerator.Shuffle<char>(result);
        return new(result);
    }

    public static PasswordStrength Judge(string password, params IEnumerable<string> related)
    {
        if (password.Length == 0) return new(0, "", "");
        var result = Zxcvbn.Core.EvaluatePassword(password.Length > MaxJudged ? password[..MaxJudged] : password, related.Where(r => r.Length > 2));
        var advice = result.Feedback.Warning is { Length: > 0 } warning ? warning : result.Feedback.Suggestions.FirstOrDefault() ?? "";
        return new(result.Score, result.Score switch { 0 => "Very weak", 1 => "Weak", 2 => "Fair", 3 => "Strong", _ => "Very strong" }, advice);
    }

    /// <summary>Whether a card number has a valid check digit.</summary>
    public static bool IsCardNumber(string digits)
    {
        if (digits.Length is < 12 or > 19 || !digits.All(char.IsAsciiDigit)) return false;
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var digit = digits[^(i + 1)] - '0';
            if (i % 2 == 1 && (digit *= 2) > 9) digit -= 9;
            sum += digit;
        }
        return sum % 10 == 0;
    }
}
