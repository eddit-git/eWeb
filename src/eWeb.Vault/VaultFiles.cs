using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eWeb.Core;

namespace eWeb.Vault;

public sealed record VaultContent(IReadOnlyList<Credential> Credentials, IReadOnlyList<Identity> Identities, IReadOnlyList<PaymentCard> Cards)
{
    public static VaultContent From(IVault vault) => new(vault.Credentials, vault.Identities, vault.Cards);

    /// <summary>What a vault would gain from this. The newer version of an account wins, so an old backup takes nothing away.</summary>
    public IReadOnlyList<object> MissingFrom(IVault vault)
    {
        var own = vault.Credentials.ToLookup(KeyOf);
        var byId = vault.Credentials.ToDictionary(c => c.Id);
        return
        [
            .. Credentials.Select(c => (Theirs: c, Own: byId.GetValueOrDefault(c.Id) ?? own[KeyOf(c)].FirstOrDefault()))
                .Where(p => p.Own is null || p.Own.ChangedAt < p.Theirs.ChangedAt).Select(p => p.Own is null ? p.Theirs : p.Theirs with { Id = p.Own.Id }),
            .. Identities.Where(i => vault.Identities.All(k => k.Id != i.Id)),
            .. Cards.Where(p => vault.Cards.All(k => k.Id != p.Id)),
        ];
    }

    private static (string, string) KeyOf(Credential credential) => (credential.Origin, credential.UserName.ToUpperInvariant());
}

/// <summary>An encrypted copy of a vault that opens on any PC with the password chosen for it.</summary>
public static class VaultBackup
{
    private const string Format = "eWeb Vault backup";

    // A damaged or hostile file must not be able to demand all memory of the PC.
    private const int MaxMemoryKilobytes = 1024 * 1024;

    private sealed record File(string Format, int Version, int MemoryKilobytes, int Passes, byte[] Salt, byte[] Data);

    /// <summary>Slow on purpose. Call it away from the UI thread.</summary>
    public static byte[] Write(VaultContent content, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(VaultCrypto.SaltSize);
        var key = VaultCrypto.DeriveKey(password, salt);
        var data = VaultCrypto.Encrypt(key, JsonSerializer.SerializeToUtf8Bytes(content), Format);
        return JsonSerializer.SerializeToUtf8Bytes(new File(Format, 1, VaultCrypto.MemoryKilobytes, VaultCrypto.Passes, salt, data));
    }

    /// <exception cref="FormatException">This is not a backup, or it is damaged.</exception>
    /// <returns>Null when the password is wrong.</returns>
    public static VaultContent? Read(byte[] file, string password)
    {
        File? backup;
        try { backup = JsonSerializer.Deserialize<File>(file); }
        catch (JsonException) { throw new FormatException("This file is not an eWeb Vault backup."); }
        if (backup is not { Format: Format, Salt.Length: VaultCrypto.SaltSize, MemoryKilobytes: >= 8 and <= MaxMemoryKilobytes, Passes: >= 1 and <= 20, Data: not null })
            throw new FormatException("This file is not an eWeb Vault backup.");
        if (backup.Version != 1) throw new FormatException("This backup was made by a newer version of eWeb.");
        try
        {
            var data = VaultCrypto.Decrypt(VaultCrypto.DeriveKey(password, backup.Salt, backup.MemoryKilobytes, backup.Passes), backup.Data, Format);
            return JsonSerializer.Deserialize<VaultContent>(data) ?? throw new FormatException("This backup is empty.");
        }
        catch (CryptographicException) { return null; }
        catch (JsonException) { throw new FormatException("This backup is damaged."); }
    }
}

/// <summary>The unencrypted CSV files that browsers and password managers exchange.</summary>
public static class CredentialCsv
{
    private static readonly string[] AddressNames = ["url", "login_uri", "website", "web site", "login url", "hostname"];
    private static readonly string[] UserNames = ["username", "login_username", "user name", "login", "email"];
    private static readonly string[] PasswordNames = ["password", "login_password"];
    private static readonly string[] NoteNames = ["note", "notes", "extra", "comments"];

    /// <summary>Reads exports of Chrome, Edge, Brave, Vivaldi, Firefox, Bitwarden, LastPass, KeePass and similar programs.</summary>
    /// <param name="skipped">Rows without a website or password, such as app accounts.</param>
    /// <exception cref="FormatException">The columns are not those of a password export.</exception>
    public static IReadOnlyList<Credential> Read(string text, DateTimeOffset now, out int skipped)
    {
        var rows = ReadRows(text);
        var header = rows.Count > 0 ? rows[0].Select(c => c.Trim().TrimStart('﻿').ToLowerInvariant()).ToList() : [];
        int Find(string[] names) => header.FindIndex(names.Contains);
        var (address, user, password, note) = (Find(AddressNames), Find(UserNames), Find(PasswordNames), Find(NoteNames));
        if (address < 0 || password < 0) throw new FormatException("This file has no columns for website and password.");

        List<Credential> result = [];
        skipped = 0;
        foreach (var row in rows.Skip(1))
        {
            string Cell(int index) => index >= 0 && index < row.Count ? row[index] : "";
            if (SiteOrigin.Parse(Cell(address)) is { } origin && Cell(password).Length > 0)
                result.Add(new(Guid.NewGuid(), origin, Cell(user), Cell(password), Cell(note), now));
            else skipped++;
        }
        return result;
    }

    public static string Write(IEnumerable<Credential> credentials)
    {
        var text = new StringBuilder("name,url,username,password,note\r\n");
        foreach (var c in credentials) text.AppendJoin(',', new[] { new Uri(c.Origin).Host, c.Origin + "/", c.UserName, c.Password, c.Note }.Select(Quote)).Append("\r\n");
        return text.ToString();
    }

    private static string Quote(string value) => value.AsSpan().IndexOfAny("\",\r\n") < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";

    private static List<List<string>> ReadRows(string text)
    {
        List<List<string>> rows = [];
        List<string> row = [];
        var cell = new StringBuilder();
        var isQuoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (isQuoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else isQuoted = false;
            }
            else if (c == '"' && cell.Length == 0) isQuoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c is '\r' or '\n')
            {
                row.Add(cell.ToString());
                cell.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = [];
            }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }
}
