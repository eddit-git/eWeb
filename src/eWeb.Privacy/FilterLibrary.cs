using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.Privacy;

/// <param name="ETag">What the server called this version, so an unchanged list is not downloaded again.</param>
internal sealed record DownloadState(DateTimeOffset? UpdatedAt, DateTimeOffset CheckAfter, string ETag, string Error);

/// <summary>Downloads filter lists and keeps them on this PC, shared by all profiles.</summary>
public sealed partial class FilterLibrary(AppPaths paths, HttpClient http, TimeProvider time, ILogger<FilterLibrary> logger) : IDisposable
{
    public const int MaxBytes = 30 * 1024 * 1024;

    private static readonly TimeSpan DefaultLifetime = TimeSpan.FromDays(4);
    private static readonly TimeSpan ShortestLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan LongestLifetime = TimeSpan.FromDays(14);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);
    private static readonly TimeSpan DownloadLimit = TimeSpan.FromMinutes(3);

    private readonly SemaphoreSlim _downloading = new(1, 1);
    private readonly Lazy<ConcurrentDictionary<string, DownloadState>> _states = new(() => LoadStates(paths, logger));

    private string StateFile => Path.Combine(paths.Filters, "state.json");

    /// <summary>Custom lists are named by their address, so profiles that use the same one share the file.</summary>
    internal static string GetCustomId(string address) => "custom-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address)))[..24];

    internal DownloadState? GetState(string id) => _states.Value.GetValueOrDefault(id);

    internal bool IsOutdated(string id) => GetState(id) is not { } state || state.CheckAfter <= time.GetUtcNow() || (state.UpdatedAt is not null && !File.Exists(GetPath(id)));

    /// <returns>The list as last downloaded, or null if there is none.</returns>
    internal async Task<string?> ReadAsync(string id)
    {
        try { return await File.ReadAllTextAsync(GetPath(id)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ex is not (FileNotFoundException or DirectoryNotFoundException)) logger.LogWarning(ex, "Filter list {List} could not be read", id);
            return null;
        }
    }

    /// <summary>Fetches a list if the server has a newer one.</summary>
    /// <returns>True if the stored list changed.</returns>
    internal async Task<bool> UpdateAsync(FilterList list, bool onlyOutdated, CancellationToken cancellationToken)
    {
        await _downloading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another profile may have updated it while this one was waiting.
            if (onlyOutdated && !IsOutdated(list.Id)) return false;
            return await DownloadAsync(list, cancellationToken).ConfigureAwait(false);
        }
        finally { _downloading.Release(); }
    }

    internal void Remove(string id)
    {
        _states.Value.TryRemove(id, out _);
        try { File.Delete(GetPath(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "Filter list {List} could not be deleted", id); }
        SaveStates();
    }

    public void Dispose() => _downloading.Dispose();

    private async Task<bool> DownloadAsync(FilterList list, CancellationToken cancellationToken)
    {
        var previous = GetState(list.Id);
        var hasFile = File.Exists(GetPath(list.Id));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadLimit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, list.Address);
            if (hasFile && EntityTagHeaderValue.TryParse(previous?.ETag, out var known)) request.Headers.IfNoneMatch.Add(known);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified && previous is not null)
            {
                // The text is unchanged, and so is how long it claims to be valid.
                var text = await ReadAsync(list.Id).ConfigureAwait(false) ?? "";
                Save(list.Id, previous with { CheckAfter = time.GetUtcNow() + GetLifetime(text), Error = "" });
                return false;
            }
            if (!response.IsSuccessStatusCode) return Fail($"The server answered {(int)response.StatusCode}.");
            // A list decides what reaches the user, so nobody on the way may change it.
            if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps) return Fail("The server moved the list to an address that is not encrypted.");

            await response.Content.LoadIntoBufferAsync(MaxBytes, timeout.Token).ConfigureAwait(false);
            var content = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!LooksLikeList(content)) return Fail("The server sent something that is not a filter list.");
            await Task.Run(() => AtomicFile.WriteAllText(GetPath(list.Id), content), CancellationToken.None).ConfigureAwait(false);
            var now = time.GetUtcNow();
            Save(list.Id, new(now, now + GetLifetime(content), response.Headers.ETag?.ToString() ?? "", ""));
            logger.LogInformation("Filter list {List} updated", list.Id);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return Fail("The server took too long."); }
        catch (HttpRequestException ex) { return Fail(ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded ? "The list is too large." : "The server could not be reached.", ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Fail("The list could not be saved.", ex); }

        bool Fail(string message, Exception? exception = null)
        {
            logger.LogWarning(exception, "Filter list {List} was not updated: {Reason}", list.Id, message);
            Save(list.Id, new(previous?.UpdatedAt, time.GetUtcNow() + RetryAfterFailure, previous?.ETag ?? "", message));
            return false;
        }
    }

    internal static TimeSpan GetLifetime(string list)
    {
        // The note is in the header, so there is no need to search megabytes for it.
        var match = ExpiresNote().Match(list, 0, Math.Min(list.Length, 4096));
        if (!match.Success) return DefaultLifetime;
        var amount = int.Parse(match.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
        var lifetime = match.Groups[2].ValueSpan.StartsWith("h", StringComparison.OrdinalIgnoreCase) ? TimeSpan.FromHours(amount) : TimeSpan.FromDays(amount);
        return lifetime < ShortestLifetime ? ShortestLifetime : lifetime > LongestLifetime ? LongestLifetime : lifetime;
    }

    /// <summary>Tells a list from the web page a server may send instead.</summary>
    internal static bool LooksLikeList(string text)
    {
        var start = text.AsSpan().TrimStart("﻿ \t\r\n");
        return start.Length > 0 && start[0] != '<' && start[0] != '{' && !start.Contains('\0');
    }

    private string GetPath(string id) => Path.Combine(paths.Filters, id + ".txt");

    private void Save(string id, DownloadState state)
    {
        _states.Value[id] = state;
        SaveStates();
    }

    private void SaveStates()
    {
        lock (_states)
        {
            try { AtomicFile.WriteAllText(StateFile, JsonSerializer.Serialize(_states.Value.ToDictionary())); }
            // Without the file, lists are only checked again sooner.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "The state of filter lists could not be saved"); }
        }
    }

    private static ConcurrentDictionary<string, DownloadState> LoadStates(AppPaths paths, ILogger logger)
    {
        try
        {
            var file = Path.Combine(paths.Filters, "state.json");
            if (File.Exists(file)) return new(JsonSerializer.Deserialize<Dictionary<string, DownloadState>>(File.ReadAllText(file)) ?? []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { logger.LogWarning(ex, "The state of filter lists could not be read"); }
        return [];
    }

    [GeneratedRegex(@"^[!#]\s*Expires:\s*(\d{1,4})\s*(d|h)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ExpiresNote();
}
