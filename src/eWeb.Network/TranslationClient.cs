using System.Net.Http.Json;
using System.Text.Json;
using eWeb.Core;

namespace eWeb.Network;

/// <summary>Speaks the interface of LibreTranslate.</summary>
public sealed class TranslationClient(HttpClient http) : ITranslationClient
{
    private const int MaxResponseBytes = 4 * 1024 * 1024;

    public async Task<IReadOnlyList<string>> TranslateAsync(Uri server, string language, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, server) { Content = JsonContent.Create(new { q = texts, source = "auto", target = language, format = "text" }) };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) throw new TranslationException($"The translation server answered with error {(int)response.StatusCode}.");
            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, cancellationToken);
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var answer = document.RootElement.GetProperty("translatedText").EnumerateArray().Select(t => t.GetString() ?? "").ToList();
            return answer.Count == texts.Count ? answer : throw new TranslationException("The translation server left out some texts.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException) { throw new TranslationException("The translation server could not be reached or gave an answer that eWeb does not understand.", ex); }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested) { throw new TranslationException("The translation server took too long.", ex); }
    }
}