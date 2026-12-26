using System.Text;

namespace eWeb.Security;

/// <param name="DisplayHost">The host to show: readable, or in its raw xn-- form when it could be imitating another site.</param>
public sealed record HostInspection(string DisplayHost, bool IsSuspicious);

/// <summary>Spots host names that use look-alike letters to imitate another site.</summary>
public static class HostInspector
{
    // Cyrillic and Greek letters that are indistinguishable from Latin ones in common fonts.
    private const string LatinLookAlikes = "асԁеһіјӏорԛѕԝхуỿυοαν";

    public static HostInspection Inspect(Uri address)
    {
        var ascii = address.IdnHost;
        if (!ascii.Contains("xn--", StringComparison.OrdinalIgnoreCase)) return new(ascii, false);

        string unicode;
        try { unicode = new System.Globalization.IdnMapping().GetUnicode(ascii); }
        catch (ArgumentException) { return new(ascii, true); }

        var labels = unicode.Split('.');
        var endsInLatin = labels[^1].All(char.IsAscii);
        var suspicious = labels.Any(label => MixesScripts(label) || (endsInLatin && IsAllLookAlikes(label)));
        return new(suspicious ? ascii : unicode, suspicious);
    }

    private static bool MixesScripts(string label)
    {
        var scripts = label.EnumerateRunes().Where(Rune.IsLetter).Select(GetScript).Distinct().ToList();
        // Japanese, Chinese and Korean names legitimately combine several scripts, including Latin.
        return scripts.Count > 1 && scripts.Any(s => s is Script.Cyrillic or Script.Greek or Script.Other);
    }

    private static bool IsAllLookAlikes(string label) =>
        !label.All(char.IsAscii) && label.Where(char.IsLetter).All(c => LatinLookAlikes.Contains(c));

    private static Script GetScript(Rune rune) => rune.Value switch
    {
        < 0x0250 or (>= 0x1E00 and < 0x1F00) => Script.Latin,
        >= 0x0370 and < 0x0400 or (>= 0x1F00 and < 0x2000) => Script.Greek,
        >= 0x0400 and < 0x0530 => Script.Cyrillic,
        (>= 0x3040 and < 0x3200) or (>= 0x3400 and < 0xA000) or (>= 0xAC00 and < 0xD7B0) => Script.EastAsian,
        _ => Script.Other,
    };

    private enum Script { Latin, Greek, Cyrillic, EastAsian, Other }
}
