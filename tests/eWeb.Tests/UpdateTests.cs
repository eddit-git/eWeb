using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eWeb.Core;
using eWeb.Updater;
using Xunit;

namespace eWeb.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _folder = Directory.CreateTempSubdirectory("eweb-update-").FullName;
    private readonly byte[] _installer = Encoding.UTF8.GetBytes("a new version");
    private readonly Dictionary<string, byte[]> _files = [];

    private sealed class Server(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(files.TryGetValue(request.RequestUri!.AbsoluteUri, out var file) ? new HttpResponseMessage { Content = new ByteArrayContent(file) } : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private UpdateService Create(bool isInstalled = true, string? feed = "https://updates.example/") =>
        new(new UpdateSource(feed is null ? null : new Uri(feed), Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()), new Version(1, 0, 0, 0), isInstalled), new HttpClient(new Server(_files)), _folder);

    private void Publish(string version = "1.1.0", UpdateChannel channel = UpdateChannel.Stable, string address = "https://updates.example/setup.exe", ECDsa? key = null, UpdateChannel? servedAs = null)
    {
        _files["https://updates.example/setup.exe"] = _installer;
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new { version, channel = channel.ToString(), address, sha256 = Convert.ToHexString(SHA256.HashData(_installer)), size = _installer.Length, notes = "Faster." });
        _files[$"https://updates.example/{(servedAs ?? channel).ToString().ToLowerInvariant()}.json"] = JsonSerializer.SerializeToUtf8Bytes(new { manifest, signature = (key ?? _key).SignData(manifest, HashAlgorithmName.SHA256) });
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_signed_newer_version_is_loaded_and_started_once_eweb_has_closed()
    {
        Publish();
        var updates = Create();
        var update = await updates.CheckAsync(UpdateChannel.Stable, Cancellation);
        Assert.Equal("1.1.0", update!.Version);
        Assert.False(updates.InstallReady((_, _) => Assert.Fail("Nothing was loaded yet.")));
        await updates.DownloadAsync(update, null, Cancellation);
        var started = "";
        Assert.True(updates.InstallReady((program, arguments) => started = File.ReadAllText(program) + arguments));
        Assert.Equal("a new version/update", started);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("0.9.0")]
    public async Task Older_versions_are_not_offered_even_when_signed(string version)
    {
        Publish(version == "1.0.0" ? "1.0.0.0" : version);
        Assert.Null(await Create().CheckAsync(UpdateChannel.Stable, Cancellation));
    }

    [Fact]
    public async Task Foreign_signatures_changed_manifests_other_channels_and_plain_http_are_refused()
    {
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Publish(key: foreign);
        await Assert.ThrowsAsync<UpdateException>(() => Create().CheckAsync(UpdateChannel.Stable, Cancellation));
        Publish(channel: UpdateChannel.Beta, servedAs: UpdateChannel.Stable);
        await Assert.ThrowsAsync<UpdateException>(() => Create().CheckAsync(UpdateChannel.Stable, Cancellation));
        Publish(address: "http://updates.example/setup.exe");
        await Assert.ThrowsAsync<UpdateException>(() => Create().CheckAsync(UpdateChannel.Stable, Cancellation));
        _files["https://updates.example/stable.json"] = "{}"u8.ToArray();
        await Assert.ThrowsAsync<UpdateException>(() => Create().CheckAsync(UpdateChannel.Stable, Cancellation));
        _files.Clear();
        await Assert.ThrowsAsync<UpdateException>(() => Create().CheckAsync(UpdateChannel.Stable, Cancellation));
    }

    [Fact]
    public async Task A_file_that_differs_from_the_manifest_never_starts()
    {
        Publish();
        var updates = Create();
        var update = (await updates.CheckAsync(UpdateChannel.Stable, Cancellation))!;
        _files["https://updates.example/setup.exe"] = Encoding.UTF8.GetBytes("a bad version");
        await Assert.ThrowsAsync<UpdateException>(() => updates.DownloadAsync(update, null, Cancellation));
        Assert.Empty(Directory.GetFiles(_folder));

        _files["https://updates.example/setup.exe"] = _installer;
        await updates.DownloadAsync(update, null, Cancellation);
        File.WriteAllText(Directory.GetFiles(_folder).Single(), "exchanged");
        Assert.Throws<UpdateException>(() => updates.InstallReady((_, _) => Assert.Fail("An exchanged file was started.")));
    }

    [Fact]
    public async Task Copies_without_a_source_or_an_installer_never_ask()
    {
        Assert.False(Create(feed: null).CanUpdate);
        Assert.False(Create(isInstalled: false).CanUpdate);
        await Assert.ThrowsAsync<UpdateException>(() => Create(feed: null).CheckAsync(UpdateChannel.Stable, Cancellation));
    }

    [Fact]
    public void A_portable_copy_keeps_its_data_beside_the_program()
    {
        Assert.Equal(AppPaths.Default.Root, AppPaths.FromArguments([], _folder).Root);
        File.WriteAllText(Path.Combine(_folder, AppPaths.PortableMark), "");
        Assert.Equal(Path.Combine(_folder, "Data"), AppPaths.FromArguments([], _folder).Root);
        Assert.NotEqual(Path.Combine(_folder, "Data"), AppPaths.FromArguments(["--data-dir", "x"], _folder).Root);
    }

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_folder, recursive: true);
    }
}