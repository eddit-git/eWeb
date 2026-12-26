using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Dapper;
using eWeb.Core;
using eWeb.Network;
using eWeb.Storage;
using eWeb.Vault;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace eWeb.Tests;

/// <summary>Time that only moves when a test says so, including timers and delays.</summary>
internal sealed class ManualTime : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, () => callback(state));
        timer.Change(dueTime, period);
        lock (_timers) _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan time)
    {
        _now += time;
        List<ManualTimer> due;
        lock (_timers) due = [.. _timers.Where(t => t.Due <= _now)];
        foreach (var timer in due) timer.Fire();
    }

    private sealed class ManualTimer(ManualTime time, Action callback) : ITimer
    {
        public DateTimeOffset Due { get; private set; } = DateTimeOffset.MaxValue;
        public void Fire() { Due = DateTimeOffset.MaxValue; callback(); }
        public bool Change(TimeSpan dueTime, TimeSpan period) { Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : time._now + dueTime; return true; }
        public void Dispose() => Due = DateTimeOffset.MaxValue;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}

public class ProfileVaultTests : DatabaseTest
{
    private readonly ManualTime _clock = new();

    private static Credential NewCredential(string user = "anna", string password = "correct horse 9!", string origin = "https://example.com") =>
        new(Guid.NewGuid(), origin, user, password, "my note", DateTimeOffset.UnixEpoch);

    private async Task<ProfileVault> OpenAsync()
    {
        var vault = new ProfileVault(new VaultStore(Database), NewSettings(), _clock, NullLogger<ProfileVault>.Instance);
        await vault.StartAsync();
        return vault;
    }

    [Fact]
    public async Task Items_survive_a_restart_and_are_unreadable_on_disk()
    {
        var credential = NewCredential();
        var identity = new Identity(Guid.NewGuid(), "Home") { FirstName = "Annabella", Street = "Secretstreet 5" };
        var card = new PaymentCard(Guid.NewGuid(), "Visa", "A Nowak", "4111111111111111", 5, 2030);
        using (var vault = await OpenAsync()) await vault.SaveAsync(credential, identity, card);
        CloseDatabase();

        foreach (var file in Directory.GetFiles(Profile.Root))
        {
            var bytes = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
            foreach (var secret in new[] { "anna", "correct horse", "my note", "example.com", "Annabella", "Secretstreet", "Nowak", "4111111111111111" })
            {
                Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)));
                Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(secret)));
            }
        }

        using var reopened = await OpenAsync();
        Assert.Equal(credential, Assert.Single(reopened.Credentials));
        Assert.Equal(identity, Assert.Single(reopened.Identities));
        Assert.Equal(card, Assert.Single(reopened.Cards));
        Assert.Equal("1111", card.LastDigits);
    }

    [Fact]
    public async Task Changed_or_moved_data_is_rejected()
    {
        var (first, second) = (NewCredential("first"), NewCredential("second"));
        using (var vault = await OpenAsync()) await vault.SaveAsync(first, second);
        // The encrypted text of one entry under the id of another must not be accepted.
        await Database.WriteAsync(c =>
        {
            c.Execute("UPDATE PasswordEntries SET Data = (SELECT Data FROM PasswordEntries WHERE Id = @a) WHERE Id = @b", new { a = first.Id.ToString("N"), b = second.Id.ToString("N") });
        });
        using var reopened = await OpenAsync();
        Assert.Equal("first", Assert.Single(reopened.Credentials).UserName);

        var key = new byte[32];
        var data = VaultCrypto.Encrypt(key, "secret"u8, "place");
        Assert.Equal("secret"u8.ToArray(), VaultCrypto.Decrypt(key, data, "place"));
        Assert.NotEqual(data, VaultCrypto.Encrypt(key, "secret"u8, "place"));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => VaultCrypto.Decrypt(key, data, "elsewhere"));
        data[^1] ^= 1;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => VaultCrypto.Decrypt(key, data, "place"));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => VaultCrypto.Decrypt(key, [1, 2, 3], "place"));
    }

    [Fact]
    public async Task A_master_password_is_needed_after_a_restart_and_can_be_removed()
    {
        using (var vault = await OpenAsync())
        {
            await vault.SaveAsync(NewCredential());
            await vault.SetMasterPasswordAsync("long master password");
            Assert.True(vault.HasMasterPassword);
            Assert.False(vault.IsLocked);
        }
        using (var vault = await OpenAsync())
        {
            Assert.True(vault.IsLocked);
            Assert.Empty(vault.Credentials);
            await Assert.ThrowsAsync<InvalidOperationException>(() => vault.SaveAsync(NewCredential()));
            await Assert.ThrowsAsync<InvalidOperationException>(() => vault.SetMasterPasswordAsync(null));
            Assert.False(await vault.UnlockAsync("wrong"));
            Assert.True(vault.IsLocked);
            Assert.True(await vault.UnlockAsync("long master password"));
            Assert.Single(vault.Credentials);
            Assert.True(await vault.VerifyMasterPasswordAsync("long master password"));
            Assert.False(await vault.VerifyMasterPasswordAsync("Long master password"));
            await vault.SetMasterPasswordAsync(null);
        }
        using var open = await OpenAsync();
        Assert.False(open.HasMasterPassword);
        Assert.Single(open.Credentials);
    }

    [Fact]
    public async Task The_vault_locks_itself_after_a_time_without_use()
    {
        using var vault = await OpenAsync();
        await vault.SaveAsync(NewCredential());
        _clock.Advance(TimeSpan.FromHours(5));
        vault.Lock();
        Assert.False(vault.IsLocked); // Locking means nothing without a master password.

        await vault.SetMasterPasswordAsync("long master password");
        _clock.Advance(TimeSpan.FromMinutes(10));
        vault.Touch();
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(vault.IsLocked);
        _clock.Advance(TimeSpan.FromMinutes(6));
        Assert.True(vault.IsLocked);
        Assert.Empty(vault.Credentials);
    }

    [Fact]
    public async Task Erasing_removes_everything_including_the_master_password()
    {
        using (var vault = await OpenAsync())
        {
            await vault.SaveAsync(NewCredential());
            await vault.SetMasterPasswordAsync("forgotten");
            vault.Lock();
            await vault.EraseAsync();
            Assert.False(vault.IsLocked);
            await vault.SaveAsync(NewCredential("new"));
        }
        using var reopened = await OpenAsync();
        Assert.Equal("new", Assert.Single(reopened.Credentials).UserName);
    }

    [Fact]
    public async Task A_key_windows_cannot_open_is_reported_and_never_replaced()
    {
        using (var vault = await OpenAsync()) await vault.SaveAsync(NewCredential());
        await Database.WriteAsync(c => { c.Execute("UPDATE VaultKey SET KeyData = x'0102'"); });
        using var broken = await OpenAsync();
        Assert.NotEmpty(broken.Problem);
        await Assert.ThrowsAsync<InvalidOperationException>(() => broken.SaveAsync(NewCredential()));
        await broken.EraseAsync();
        Assert.Empty(broken.Problem);
    }

    [Fact]
    public void Secrets_stay_out_of_text_that_could_be_logged()
    {
        Assert.DoesNotContain("correct", $"{NewCredential()}{new SubmittedLogin("https://a.com", "u", "correct")}{new SiteCookie("n", "correct", "a", "/", null, true, true, "Lax")}");
        Assert.DoesNotContain("4111", new PaymentCard(Guid.NewGuid(), "", "", "4111111111111111", 1, 2030).ToString());
    }
}

public class VaultFileTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Backups_need_their_password()
    {
        var content = new VaultContent([new(Guid.NewGuid(), "https://example.com", "anna", "pass word", "", Now)], [new(Guid.NewGuid(), "Home") { City = "Łódź" }], []);
        var file = VaultBackup.Write(content, "backup password");
        Assert.DoesNotContain("anna", Encoding.UTF8.GetString(file));
        var read = VaultBackup.Read(file, "backup password")!;
        Assert.Equal(content.Credentials, read.Credentials);
        Assert.Equal("Łódź", Assert.Single(read.Identities).City);
        Assert.Null(VaultBackup.Read(file, "other password"));
        Assert.Throws<FormatException>(() => VaultBackup.Read("hello"u8.ToArray(), "x"));
        Assert.Throws<FormatException>(() => VaultBackup.Read("{}"u8.ToArray(), "x"));
        // A hostile file must not make eWeb use all memory.
        Assert.Throws<FormatException>(() => VaultBackup.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(file).Replace("65536", "2000000000")), "backup password"));
    }

    [Theory]
    [InlineData("name,url,username,password,note\nExample,https://www.example.com/login?x=1,anna,\"a,\"\"b\",hi")] // Chrome, Edge, Brave
    [InlineData("\"url\",\"username\",\"password\",\"httpRealm\",\"formActionOrigin\",\"guid\"\r\n\"https://www.example.com\",\"anna\",\"a,\"\"b\",\"\",\"\",\"{1}\"\r\n")] // Firefox
    [InlineData("folder,favorite,type,name,notes,fields,reprompt,login_uri,login_username,login_password,login_totp\n,,login,Example,hi,,0,www.example.com,anna,\"a,\"\"b\",")] // Bitwarden
    public void Exports_of_other_programs_are_understood(string text)
    {
        var credential = Assert.Single(CredentialCsv.Read(text, Now, out var skipped));
        Assert.Equal(("https://www.example.com", "anna", "a,\"b"), (credential.Origin, credential.UserName, credential.Password));
        Assert.Equal(0, skipped);
    }

    [Fact]
    public void Csv_round_trips_and_skips_what_is_not_a_website()
    {
        Credential[] credentials = [new(Guid.NewGuid(), "https://example.com:8443", "a\"b,c", "line\nbreak", "ünï", Now), new(Guid.NewGuid(), "http://localhost", "", " spaces ", "", Now)];
        var read = CredentialCsv.Read(CredentialCsv.Write(credentials) + "App,android://x@com.app/,u,p,\r\nEmpty,https://a.com,u,,\r\n", Now, out var skipped);
        Assert.Equal(credentials.Select(c => c with { Id = default }), read.Select(c => c with { Id = default }));
        Assert.Equal(2, skipped);
        Assert.Throws<FormatException>(() => CredentialCsv.Read("a,b\n1,2", Now, out _));
        Assert.Throws<FormatException>(() => CredentialCsv.Read("", Now, out _));
    }

    [Theory]
    [InlineData("Example.com", "https://example.com")]
    [InlineData("http://example.com:8080/path?x#y", "http://example.com:8080")]
    [InlineData("https://example.com:443", "https://example.com")]
    [InlineData("https://żółw.pl", "https://xn--w-uga1v8h.pl")]
    [InlineData("android://hash@app", null)]
    [InlineData("not a site", null)]
    [InlineData("", null)]
    public void Origins_are_exact(string text, string? origin) => Assert.Equal(origin, SiteOrigin.Parse(text));
}

public class PasswordToolsTests
{
    [Fact]
    public void Generated_passwords_follow_the_recipe()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 300; i++)
        {
            var password = PasswordTools.Generate(new(12, HasDigits: true, HasSymbols: true, AvoidsLookAlikes: true));
            Assert.Equal(12, password.Length);
            Assert.True(seen.Add(password));
            Assert.Contains(password, char.IsAsciiLetterLower);
            Assert.Contains(password, char.IsAsciiLetterUpper);
            Assert.Contains(password, char.IsAsciiDigit);
            Assert.Contains(password, c => !char.IsAsciiLetterOrDigit(c));
            Assert.DoesNotContain(password, c => "Il1O0".Contains(c));
        }
        Assert.All(Enumerable.Range(0, 50), _ => Assert.All(PasswordTools.Generate(new(30, false, false, false)), c => Assert.True(char.IsAsciiLetter(c))));
    }

    [Fact]
    public void Strength_tells_guessable_passwords_from_good_ones()
    {
        Assert.Equal(0, PasswordTools.Judge("password").Score);
        Assert.True(PasswordTools.Judge("annanowak1990", "annanowak").Score < PasswordTools.Judge("annanowak1990").Score + 1);
        Assert.Equal(4, PasswordTools.Judge(PasswordTools.Generate(new(20, true, true, false))).Score);
        Assert.Equal("", PasswordTools.Judge("").Label);
        Assert.NotNull(PasswordTools.Judge(new string('a', 100_000)));
    }

    [Theory]
    [InlineData("4111111111111111", true)]
    [InlineData("378282246310005", true)]
    [InlineData("4111111111111112", false)]
    [InlineData("4111", false)]
    [InlineData("4111 1111 1111 1111", false)]
    public void Card_numbers_are_checked(string number, bool isValid) => Assert.Equal(isValid, PasswordTools.IsCardNumber(number));
}

public class BreachClientTests
{
    private sealed class Service : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            // The SHA-1 of "password" is 5BAA61E4C9B93F3F0682250B6CF8331B7EE68FD8.
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("0018A45C4D1DEF81644B54AB7F969B88D65:0\r\n1E4C9B93F3F0682250B6CF8331B7EE68FD8:52256179\r\n") });
        }
    }

    [Fact]
    public async Task Only_five_characters_of_the_hash_are_sent()
    {
        var service = new Service();
        using var http = new HttpClient(service);
        var client = new BreachClient(http);
        Assert.Equal(52256179, await client.CountAsync("password", TestContext.Current.CancellationToken));
        Assert.Equal("https://api.pwnedpasswords.com/range/5BAA6", service.Request!.RequestUri!.AbsoluteUri);
        Assert.Equal("true", Assert.Single(service.Request.Headers.GetValues("Add-Padding")));
        Assert.Equal(0, await client.CountAsync("something else", TestContext.Current.CancellationToken));
    }
}
