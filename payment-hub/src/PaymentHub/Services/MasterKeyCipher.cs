using System.Security.Cryptography;
using System.Text;

namespace PaymentHub.Services;

// Encrypts/decrypts small secrets (the bank API key) with AES-256-GCM.
// The master key comes from configuration (user-secrets / environment variable), NEVER from the database,
// so a leaked database dump alone does not reveal any bank key.
//
// Stored format:  v1.<Base64( nonce(12) | tag(16) | ciphertext )>
// "v1" allows a future master-key rotation. The "context" string is authenticated (AAD): a ciphertext
// copied to a different bank row will fail to decrypt.
public sealed class MasterKeyCipher
{
    private const string Version = "v1";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[]? _key;

    public bool IsConfigured => _key is not null;

    public MasterKeyCipher(IConfiguration config, ILogger<MasterKeyCipher> logger)
    {
        var base64 = config["Kms:MasterKey"];
        if (string.IsNullOrWhiteSpace(base64))
        {
            logger.LogWarning("Kms:MasterKey is not set. Encrypted bank API keys cannot be stored or read.");
            return;
        }

        try
        {
            var key = Convert.FromBase64String(base64.Trim());
            if (key.Length != 32) throw new FormatException("Master key must be exactly 32 bytes.");
            _key = key;
        }
        catch (FormatException)
        {
            logger.LogError("Kms:MasterKey must be 32 random bytes encoded as Base64.");
        }
    }

    public string Encrypt(string plaintext, string context)
    {
        var key = RequireKey();
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var data = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[data.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, data, cipher, tag, Encoding.UTF8.GetBytes(context));

        var payload = new byte[NonceSize + TagSize + cipher.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, payload, NonceSize, TagSize);
        Buffer.BlockCopy(cipher, 0, payload, NonceSize + TagSize, cipher.Length);
        return $"{Version}.{Convert.ToBase64String(payload)}";
    }

    public string Decrypt(string stored, string context)
    {
        var key = RequireKey();
        var parts = stored.Split('.', 2);
        if (parts.Length != 2 || parts[0] != Version)
            throw new CryptographicException("Unsupported ciphertext format.");

        var payload = Convert.FromBase64String(parts[1]);
        if (payload.Length < NonceSize + TagSize)
            throw new CryptographicException("Ciphertext is too short.");

        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var cipher = payload.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes(context));
        return Encoding.UTF8.GetString(plain);
    }

    private byte[] RequireKey() =>
        _key ?? throw new InvalidOperationException(
            "Kms:MasterKey is not configured. Set it with: dotnet user-secrets set \"Kms:MasterKey\" \"<base64>\"");
}
