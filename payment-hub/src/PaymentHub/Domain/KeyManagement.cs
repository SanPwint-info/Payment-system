namespace PaymentHub.Domain;

public static class KeyStatus
{
    public const string Active  = "ACTIVE";
    public const string Retired = "RETIRED";   // bank keys only: replaced by a newer key
    public const string Revoked = "REVOKED";   // switched off by an admin
}

public static class KeyTypes
{
    public const string Hub  = "HUB";    // key the BANK uses when calling the Hub (inbound, stored as hash)
    public const string Bank = "BANK";   // key the HUB uses when calling the bank (outbound, stored encrypted)
}

public static class KeyAuditActions
{
    public const string HubKeyIssued  = "HUB_KEY_ISSUED";
    public const string HubKeyRotated = "HUB_KEY_ROTATED";
    public const string HubKeyRevoked = "HUB_KEY_REVOKED";
    public const string BankKeySet    = "BANK_KEY_SET";
    public const string BankKeyRevoked = "BANK_KEY_REVOKED";
}

// Table hub_api_keys: keys issued TO a bank so it can call the Hub (X-Hub-Api-Key).
// Only the SHA-256 hash is stored; the plain key is shown once when it is created.
public class HubApiKey
{
    public int Id { get; set; }
    public int BankProviderId { get; set; }
    public BankProvider? BankProvider { get; set; }
    public string? Label { get; set; }
    public string KeyPrefix { get; set; } = "";      // first characters, only to recognise a key in the UI
    public string KeyHash { get; set; } = "";        // SHA-256 hex of the full key
    public string Status { get; set; } = KeyStatus.Active;
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime? ExpiresAt { get; set; }         // set during rotation = end of the grace period
    public DateTime? RevokedAt { get; set; }
    public string? RevokedBy { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public int? ReplacedByKeyId { get; set; }        // the new key that replaced this one in a rotation
}

// Table bank_api_keys: the key the Hub SENDS to the bank (X-Bank-Api-Key).
// It must be readable by the Hub, so it is stored ENCRYPTED (AES-256-GCM), never as plain text.
public class BankApiKey
{
    public int Id { get; set; }
    public int BankProviderId { get; set; }
    public BankProvider? BankProvider { get; set; }
    public string KeyCiphertext { get; set; } = "";  // "v1.<base64(nonce|tag|ciphertext)>"
    public string KeyHint { get; set; } = "";        // e.g. "****a1b2", so admins can tell keys apart
    public string Status { get; set; } = KeyStatus.Active;
    public DateTime CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime? RetiredAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}

// Table key_audit_logs: who did what to which key, and when. Never contains key material.
public class KeyAuditLog
{
    public long Id { get; set; }
    public DateTime OccurredAt { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string KeyType { get; set; } = "";
    public int? KeyId { get; set; }
    public int? BankProviderId { get; set; }
    public BankProvider? BankProvider { get; set; }
    public string? Details { get; set; }
    public string? IpAddress { get; set; }
}
