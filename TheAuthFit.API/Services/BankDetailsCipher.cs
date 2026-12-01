using System.Security.Cryptography;
using System.Text;

namespace TheAuthFit.API.Services;

/// <summary>
/// Encrypts/decrypts the one genuinely sensitive field in Refer & Earn: a referrer's bank
/// account number. It has to be reversible (unlike a password hash) because admin needs to
/// actually read it back to make the manual bank transfer - so it's AES-256-GCM with a key
/// kept only in appsettings (Referrals:BankEncryptionKey), never in the database.
/// </summary>
public interface IBankDetailsCipher
{
    string Encrypt(string plainText);
    string Decrypt(string cipherText);
}

public class BankDetailsCipher : IBankDetailsCipher
{
    private readonly byte[] _key;

    public BankDetailsCipher(IConfiguration config)
    {
        var base64Key = config["Referrals:BankEncryptionKey"];
        if (string.IsNullOrWhiteSpace(base64Key))
            throw new InvalidOperationException(
                "Referrals:BankEncryptionKey is missing from appsettings.json. " +
                "Generate one with: openssl rand -base64 32");
        _key = Convert.FromBase64String(base64Key);
        if (_key.Length != 32)
            throw new InvalidOperationException("Referrals:BankEncryptionKey must decode to exactly 32 bytes.");
    }

    /// <summary>Output layout: base64(nonce[12] + tag[16] + ciphertext).</summary>
    public string Encrypt(string plainText)
    {
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[16];

        using var aesGcm = new AesGcm(_key, 16);
        aesGcm.Encrypt(nonce, plainBytes, cipherBytes, tag);

        var output = new byte[nonce.Length + tag.Length + cipherBytes.Length];
        Buffer.BlockCopy(nonce, 0, output, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, output, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipherBytes, 0, output, nonce.Length + tag.Length, cipherBytes.Length);
        return Convert.ToBase64String(output);
    }

    public string Decrypt(string cipherText)
    {
        var data = Convert.FromBase64String(cipherText);
        var nonce = data[..12];
        var tag = data[12..28];
        var cipherBytes = data[28..];
        var plainBytes = new byte[cipherBytes.Length];

        using var aesGcm = new AesGcm(_key, 16);
        aesGcm.Decrypt(nonce, cipherBytes, tag, plainBytes);
        return Encoding.UTF8.GetString(plainBytes);
    }
}
