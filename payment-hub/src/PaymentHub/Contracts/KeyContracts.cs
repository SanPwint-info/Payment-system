namespace PaymentHub.Contracts;

public record IssueHubKeyRequest(string? BankCode, string? Label);
public record RotateHubKeyRequest(int? GraceHours);
public record SetBankKeyRequest(string? BankCode, string? ApiKey);

// PlainKey is returned exactly once (on issue / rotate) and is never stored.
public record IssuedKeyResponse(int Id, string BankCode, string KeyPrefix, string PlainKey, DateTime? OldKeyExpiresAt);

public record BankOptionDto(string Code, string Name);
public record KeyStatusDto(bool MasterKeyConfigured, IReadOnlyList<BankOptionDto> Banks);

public record HubKeyDto(
    int Id, string BankCode, string? Label, string KeyPrefix,
    string State,                 // ACTIVE | EXPIRING | EXPIRED | REVOKED
    DateTime CreatedAt, string CreatedBy,
    DateTime? ExpiresAt, DateTime? RevokedAt, DateTime? LastUsedAt);

public record BankKeyDto(
    int Id, string BankCode, string KeyHint, string Status,
    DateTime CreatedAt, string CreatedBy, DateTime? RetiredAt, DateTime? LastUsedAt);

public record KeyAuditDto(
    long Id, DateTime OccurredAt, string Actor, string Action, string KeyType,
    int? KeyId, string? BankCode, string? Details, string? IpAddress);
