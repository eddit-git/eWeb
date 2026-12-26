using eWeb.Core;

namespace eWeb.Privacy;

/// <summary>Splits selectors with operators that browsers do not have, such as <c>div:has-text(Sponsored)</c>, into steps.</summary>
internal static class ProceduralSelector
{
    private static readonly Dictionary<string, string> Operators = new()
    {
        ["has-text"] = "has-text", ["-abp-contains"] = "has-text", ["contains"] = "has-text",
        ["min-text-length"] = "min-text-length", ["matches-css"] = "matches-css", ["upward"] = "upward", ["nth-ancestor"] = "upward",
    };

    private static readonly HashSet<string> Unsupported =
    [
        "xpath", "remove", "style", "matches-path", "matches-attr", "matches-prop", "matches-media", "matches-css-before", "matches-css-after", "watch-attr", "others",
        "-abp-properties", "-abp-has", "if", "if-not", "remove-attr", "remove-class", "properties", "shadow",
    ];

    /// <returns>The steps, or null when plain CSS is enough.</returns>
    public static IReadOnlyList<HidingStep>? Parse(string selector, out bool isSupported)
    {
        isSupported = true;
        if (!selector.Contains(':')) return null;
        List<HidingStep> steps = [];
        var start = 0;
        var depth = 0;
        char quote = default;
        for (var i = 0; i < selector.Length; i++)
        {
            var c = selector[i];
            if (c == '\\') { i++; continue; }
            if (quote != default) { if (c == quote) quote = default; continue; }
            if (c is '"' or '\'') { quote = c; continue; }
            if (c is '(' or '[') { depth++; continue; }
            if (c is ')' or ']') { depth--; continue; }
            if (c != ':') continue;

            var open = i + 1;
            while (open < selector.Length && (char.IsAsciiLetterOrDigit(selector[open]) || selector[open] == '-')) open++;
            if (open == selector.Length || selector[open] != '(') continue;
            var name = selector[(i + 1)..open];
            if (Unsupported.Contains(name)) { isSupported = false; return null; }
            if (!Operators.TryGetValue(name, out var kind)) continue;

            var close = FindClose(selector, open);
            // Inside :has() or :not() the operator would need an evaluator of its own.
            if (depth > 0 || close < 0) { isSupported = false; return null; }
            if (selector[start..i] is { Length: > 0 } css) steps.Add(new("css", css));
            else if (steps.Count == 0) steps.Add(new("css", "*"));
            var argument = selector[(open + 1)..close].Trim();
            if (!IsValid(kind, argument)) { isSupported = false; return null; }
            steps.Add(new(kind, argument));
            i = close;
            start = close + 1;
        }
        if (steps.Count == 0) return null;
        if (selector[start..].TrimEnd() is { Length: > 0 } tail)
        {
            // "a:has-text(x), b" are two rules in one.
            if (tail.Contains(',')) { isSupported = false; return null; }
            steps.Add(new("css", tail));
        }
        return steps;
    }

    private static bool IsValid(string kind, string argument) => kind switch
    {
        "min-text-length" => int.TryParse(argument, out var length) && length > 0,
        "matches-css" => argument.Contains(':'),
        _ => argument.Length > 0,
    };

    private static int FindClose(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '\\') i++;
            else if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0) return i;
        }
        return -1;
    }
}
