using System.Security.Cryptography;
using System.Text;
using NSec.Cryptography;

namespace eWeb.Vault;

/// <summary>AES-256-GCM for data and Argon2id for passwords people type.</summary>
internal static class VaultCrypto
{
    public const int KeySize = 32;
    public const int SaltSize = 16;

    // The second recommendation of RFC 9106: 64 MiB and three passes.
    public const int MemoryKilobytes = 64 * 1024;
    public const int Passes = 3;

    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <param name="context">Bound to the result, so encrypted values cannot be moved to another place.</param>
    public static byte[] Encrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, string context)
    {
        var result = new byte[NonceSize + data.Length + TagSize];
        var nonce = result.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, data, result.AsSpan(NonceSize, data.Length), result.AsSpan(NonceSize + data.Length), Encoding.UTF8.GetBytes(context));
        return result;
    }

    /// <exception cref="CryptographicException">The key is wrong, or the data was changed.</exception>
    public static byte[] Decrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> encrypted, string context)
    {
        if (encrypted.Length < NonceSize + TagSize) throw new CryptographicException("The encrypted data is incomplete.");
        var data = new byte[encrypted.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(encrypted[..NonceSize], encrypted[NonceSize..^TagSize], encrypted[^TagSize..], data, Encoding.UTF8.GetBytes(context));
        return data;
    }

    /// <summary>Slow on purpose. Call it away from the UI thread.</summary>
    public static byte[] DeriveKey(string password, byte[] salt, int memoryKilobytes = MemoryKilobytes, int passes = Passes) =>
        PasswordBasedKeyDerivationAlgorithm.Argon2id(new Argon2Parameters { DegreeOfParallelism = 1, MemorySize = memoryKilobytes, NumberOfPasses = passes })
            .DeriveBytes(Encoding.UTF8.GetBytes(password.Normalize()), salt, KeySize);
}
