using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eWeb.Core;
using eWeb.Vault;

namespace eWeb.Backup;

/// <summary>
/// The file format: a line that names it, a line of JSON about the content, and a ZIP with the database and, only in encrypted
/// files, the readable vault. A password encrypts the ZIP with AES-256-GCM and a key from Argon2id. The line of JSON is bound to it.
/// </summary>
internal static class BackupFile
{
    public const string Extension = ".ewebbackup";
    private const string FirstLine = "eWeb backup 1";
    private const int MaxHeader = 16 * 1024;
    private const int MaxMemoryKilobytes = 1024 * 1024;
    private const long MaxDatabase = 8L * 1024 * 1024 * 1024;

    internal sealed record Header(DateTimeOffset MadeAt, string ProfileId, string ProfileName, string Version, BackupParts Parts, BackupKind Kind, string Hash, byte[]? Salt, int MemoryKilobytes, int Passes)
    {
        /// <summary>Everything except the hash, which is only known after encryption.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string Context => JsonSerializer.Serialize(this with { Hash = "" });
    }

    public static void Write(string path, Header header, string database, VaultContent? vault, string? password)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntryFromFile(database, "profile.db", CompressionLevel.Optimal);
            if (vault is not null)
            {
                using var entry = archive.CreateEntry("vault.json").Open();
                JsonSerializer.Serialize(entry, vault);
            }
        }
        var content = zip.ToArray();
        if (password is not null)
        {
            header = header with { Salt = RandomNumberGenerator.GetBytes(VaultCrypto.SaltSize), MemoryKilobytes = VaultCrypto.MemoryKilobytes, Passes = VaultCrypto.Passes };
            content = VaultCrypto.Encrypt(VaultCrypto.DeriveKey(password, header.Salt), content, header.Context);
        }
        header = header with { Hash = Convert.ToHexString(SHA256.HashData(content)) };

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".new";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes($"{FirstLine}\n{JsonSerializer.Serialize(header)}\n"));
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            // A backup that cannot be read back is worse than none.
            Read(temporary, out _);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public static Header ReadHeader(string path)
    {
        using var stream = File.OpenRead(path);
        return ReadHeader(stream);
    }

    /// <summary>Reads the content and compares it with its hash.</summary>
    public static Header Read(string path, out byte[] content)
    {
        using var stream = File.OpenRead(path);
        var header = ReadHeader(stream);
        content = new byte[checked((int)(stream.Length - stream.Position))];
        stream.ReadExactly(content);
        if (Convert.ToHexString(SHA256.HashData(content)) != header.Hash) throw new BackupException("This backup is damaged: its content does not match its checksum.");
        return header;
    }

    /// <returns>Null when the password is wrong, or somebody changed the file.</returns>
    public static byte[]? Decrypt(Header header, byte[] content, string? password)
    {
        if (header.Salt is not { } salt) return content;
        if (password is null) return null;
        if (salt.Length != VaultCrypto.SaltSize || header.MemoryKilobytes is < 8 or > MaxMemoryKilobytes || header.Passes is < 1 or > 20) throw new BackupException("This backup is damaged.");
        try { return VaultCrypto.Decrypt(VaultCrypto.DeriveKey(password, salt, header.MemoryKilobytes, header.Passes), content, header.Context); }
        catch (CryptographicException) { return null; }
    }

    public static VaultContent? Extract(byte[] zip, string database)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var entry = archive.GetEntry("profile.db") ?? throw new BackupException("This backup is incomplete.");
        using (var source = entry.Open())
        using (var target = new FileStream(database, FileMode.CreateNew, FileAccess.Write))
        {
            var buffer = new byte[81920];
            for (int read; (read = source.Read(buffer)) > 0;)
            {
                target.Write(buffer, 0, read);
                if (target.Length > MaxDatabase) throw new BackupException("This backup is too large.");
            }
        }
        if (archive.GetEntry("vault.json") is not { } vault) return null;
        using var stream = vault.Open();
        return JsonSerializer.Deserialize<VaultContent>(stream);
    }

    private static Header ReadHeader(Stream stream)
    {
        if (ReadLine(stream) is not { } first || !first.StartsWith("eWeb backup ", StringComparison.Ordinal)) throw new BackupException("This file is not an eWeb backup.");
        if (first != FirstLine) throw new BackupException("This backup was made by a newer version of eWeb.");
        try
        {
            if (ReadLine(stream) is { } line && JsonSerializer.Deserialize<Header>(line) is { ProfileId: not null, ProfileName: not null, Version: not null, Hash: not null } header) return header with { Parts = header.Parts & BackupParts.All };
        }
        catch (JsonException) { }
        throw new BackupException("This backup is damaged.");
    }

    private static string? ReadLine(Stream stream)
    {
        var line = new List<byte>();
        for (int next; (next = stream.ReadByte()) != '\n'; line.Add((byte)next))
            if (next < 0 || line.Count >= MaxHeader) return null;
        return Encoding.UTF8.GetString([.. line]);
    }
}