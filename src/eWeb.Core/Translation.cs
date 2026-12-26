using System.Globalization;

namespace eWeb.Core;

public static class Translation
{
    /// <summary>Languages that both Google Translate and LibreTranslate know under the same code.</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages { get; } =
    [
        ("ar", "Arabic"), ("bg", "Bulgarian"), ("cs", "Czech"), ("da", "Danish"), ("de", "German"), ("el", "Greek"), ("en", "English"), ("es", "Spanish"), ("et", "Estonian"),
        ("fa", "Persian"), ("fi", "Finnish"), ("fr", "French"), ("he", "Hebrew"), ("hi", "Hindi"), ("hu", "Hungarian"), ("id", "Indonesian"), ("it", "Italian"), ("ja", "Japanese"),
        ("ko", "Korean"), ("lt", "Lithuanian"), ("lv", "Latvian"), ("nl", "Dutch"), ("pl", "Polish"), ("pt", "Portuguese"), ("ro", "Romanian"), ("ru", "Russian"), ("sk", "Slovak"),
        ("sl", "Slovenian"), ("sv", "Swedish"), ("th", "Thai"), ("tr", "Turkish"), ("uk", "Ukrainian"), ("vi", "Vietnamese"),
    ];

    /// <summary>The language of Windows, if it is one of them.</summary>
    public static string OwnLanguage { get; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is var own && Languages.Any(l => l.Code == own) ? own : "en";

    /// <returns>Where a server of this address takes requests, or null when texts would travel there unprotected.</returns>
    public static Uri? ToServer(string address) =>
        Uri.TryCreate(address.TrimEnd('/') + "/translate", UriKind.Absolute, out var server) && server.UserInfo.Length == 0 && server.Query.Length == 0
        && (server.Scheme == Uri.UriSchemeHttps || server.Scheme == Uri.UriSchemeHttp && server.IsLoopback) ? server : null;

    public static Uri GooglePage(Uri page, string language) => new($"https://translate.google.com/translate?sl=auto&tl={language}&u={Uri.EscapeDataString(page.AbsoluteUri)}");

    public static Uri GoogleText(string text, string language) => new($"https://translate.google.com/?sl=auto&tl={language}&op=translate&text={Uri.EscapeDataString(text)}");

    /// <summary>Splits texts into requests that a small server can handle. Returns where each one begins and how many texts it has.</summary>
    public static IEnumerable<(int First, int Count)> Split(IReadOnlyList<string> texts, int mostTexts = 40, int mostCharacters = 4000)
    {
        for (var first = 0; first < texts.Count;)
        {
            var (count, length) = (0, 0);
            while (first + count < texts.Count && count < mostTexts && (count == 0 || length + texts[first + count].Length <= mostCharacters)) length += texts[first + count++].Length;
            yield return (first, count);
            first += count;
        }
    }
}

public interface ITranslationClient
{
    /// <returns>As many texts as were given, in the same order.</returns>
    /// <exception cref="TranslationException">The server did not answer as expected.</exception>
    Task<IReadOnlyList<string>> TranslateAsync(Uri server, string language, IReadOnlyList<string> texts, CancellationToken cancellationToken);
}

public sealed class TranslationException(string message, Exception? inner = null) : Exception(message, inner);