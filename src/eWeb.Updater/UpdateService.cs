using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using eWeb.Core;

namespace eWeb.Updater;

/// <param name="Feed">The folder with stable.json and beta.json, or null when this build has no update source.</param>
/// <param name="PublicKey">What belongs to the key that signs updates, as SubjectPublicKeyInfo in Base64.</param>
/// <param name="Version">Of the running eWeb.</param>
/// <param name="IsInstalled">Whether the installer put this copy in place.</param>
public sealed record UpdateSource(Uri? Feed, string PublicKey, Version Version, bool IsInstalled);

public sealed class UpdateService(UpdateSource source, HttpClient network, string folder) : IUpdateService
{
    private const int MaxManifest = 100_000;
    private const long MaxInstaller = 1_000_000_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private UpdateManifest? _ready;

    private string Installer => Path.Combine(folder, "eWeb Setup.exe");

    public bool CanUpdate => Obstacle.Length == 0;

    public string Obstacle => source.Feed is null || source.PublicKey.Length == 0 ? "This build of eWeb has no update source. Install new versions yourself."
        : !source.IsInstalled ? "This copy was not installed, so it does not update itself. Replace its files with those of the new version." : "";

    public async Task<UpdateManifest?> CheckAsync(UpdateChannel channel, CancellationToken cancellation = default)
    {
        if (!CanUpdate) throw new UpdateException(Obstacle);
        try
        {
            using var answer = await network.GetAsync(new Uri(source.Feed!, channel == UpdateChannel.Beta ? "beta.json" : "stable.json"), HttpCompletionOption.ResponseHeadersRead, cancellation);
            answer.EnsureSuccessStatusCode();
            if (answer.Content.Headers.ContentLength > MaxManifest) throw new UpdateException("The answer of the update server is too large.");
            var content = new byte[MaxManifest + 1];
            await using var stream = await answer.Content.ReadAsStreamAsync(cancellation);
            var length = await stream.ReadAtLeastAsync(content, content.Length, throwOnEndOfStream: false, cancellation);
            if (length > MaxManifest) throw new UpdateException("The answer of the update server is too large.");
            var manifest = Open(content.AsSpan(0, length), source.PublicKey);
            if (manifest.Channel != channel) throw new UpdateException("The update server answered for another channel.");
            // An older version with a valid signature could bring back faults that are known by now.
            return Version.Parse(manifest.Version) > source.Version ? manifest : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException && !cancellation.IsCancellationRequested) { throw new UpdateException("The update server could not be reached.", ex); }
    }

    /// <summary>Reads a manifest after checking who signed it.</summary>
    internal static UpdateManifest Open(ReadOnlySpan<byte> content, string publicKey)
    {
        try
        {
            var signed = JsonSerializer.Deserialize<SignedManifest>(content, Json);
            if (signed is not { Manifest.Length: > 0, Signature.Length: > 0 }) throw new UpdateException("The update has no signature.");
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (!key.VerifyData(signed.Manifest, signed.Signature, HashAlgorithmName.SHA256)) throw new UpdateException("The signature of the update is wrong. It was not installed.");
            if (JsonSerializer.Deserialize<UpdateManifest>(signed.Manifest, Json) is not { } manifest || !Version.TryParse(manifest.Version, out _) || manifest.Sha256 is not { Length: 64 }
                || manifest.Size is <= 0 or > MaxInstaller || !Uri.TryCreate(manifest.Address, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps) throw new UpdateException("The update is described wrongly.");
            return manifest;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException) { throw new UpdateException("The answer of the update server is damaged.", ex); }
    }

    public async Task DownloadAsync(UpdateManifest update, IProgress<double>? progress = null, CancellationToken cancellation = default)
    {
        _ready = null;
        try
        {
            Directory.CreateDirectory(folder);
            using (var answer = await network.GetAsync(new Uri(update.Address), HttpCompletionOption.ResponseHeadersRead, cancellation))
            {
                answer.EnsureSuccessStatusCode();
                await using var input = await answer.Content.ReadAsStreamAsync(cancellation);
                await using var output = File.Create(Installer);
                var buffer = new byte[81920];
                for (var total = 0L; await input.ReadAsync(buffer, cancellation) is > 0 and var count;)
                {
                    if ((total += count) > update.Size) throw new UpdateException("The update is larger than announced.");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                    progress?.Report((double)total / update.Size);
                }
            }
            await using var file = OpenChecked(update);
            _ready = update;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException) { throw new UpdateException("The update could not be loaded.", ex); }
        finally { if (_ready is null) Clean(); }
    }

    /// <summary>Starts the installer that was loaded, if there is one. Called when eWeb has closed.</summary>
    /// <param name="start">Starts a program with arguments.</param>
    public bool InstallReady(Action<string, string> start)
    {
        if (_ready is not { } update) return false;
        // Stays open, so that nothing can exchange the file between the check and the start.
        using var file = OpenChecked(update);
        start(Installer, "/update");
        return true;
    }

    /// <summary>Removes the installer of an update that is done.</summary>
    public void Clean()
    {
        try { File.Delete(Installer); }
        // Still running. The next start tries again.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private FileStream OpenChecked(UpdateManifest update)
    {
        var file = new FileStream(Installer, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length == update.Size && Convert.ToHexString(SHA256.HashData(file)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase)) return file;
        file.Dispose();
        throw new UpdateException("The update was damaged on its way. It was not installed.");
    }

    private sealed record SignedManifest(byte[] Manifest, byte[] Signature);
}