namespace PaymentHub.Contracts;

// ===== Wire contract with the Core Bank Service =====
// Matches the teammate's docs/api-contract.md (camelCase JSON).
// The idempotency key is sent ONLY in the X-Idempotency-Key header, not in the body.

// value is a whole-number string, e.g. "125000" (MMK has no decimals)
public record BankAmount(string Value, string Currency);

public record BankParty(string AccountNumber, string Name);

// messageType "0200" = financial transaction request
public record BankProcessRequest(
    string MessageType,
    string HubReference,
    BankParty Payer,
    BankParty Payee,
    BankAmount Amount);

// messageType "0210" = financial transaction response (HTTP 200 for both APPROVED and DECLINED)
public record BankProcessResponse(
    string MessageType,
    Guid IdempotencyKey,
    string Status,              // APPROVED | DECLINED
    string ResponseCode,        // 00, 51, 12, 14
    string ResponseMessage,
    string? BankReference,      // null when DECLINED
    BankAmount? Amount,
    DateTimeOffset? ProcessedAt);

// 400 / 401 bodies: { "status": "ERROR", "code": "INVALID_API_KEY", ... }
public record BankErrorResponse(string? Status, string? Code, string? Message);
