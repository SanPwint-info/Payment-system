namespace PaymentHub.Contracts;

public record LoginRequest(string? Username, string? Password);

public class AdminTransactionQuery
{
    public string? Status { get; set; }              // PENDING | SUCCESS | FAILED | UNKNOWN
    public string? Search { get; set; }              // hub reference, bank reference or account number
    public DateTimeOffset? FromUtc { get; set; }     // created_at >= FromUtc
    public DateTimeOffset? ToUtc { get; set; }       // created_at <  ToUtc
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public record PagedResult<T>(int Total, int Page, int PageSize, IReadOnlyList<T> Items);

public record AdminTransactionDto(
    Guid Id,
    string HubReference,
    string? BankReference,
    string BankCode,
    string PayerAccount,
    string PayerName,
    string PayeeAccount,
    string PayeeName,
    decimal Amount,
    string Currency,
    string? Purpose,
    string Status,
    string? ResponseCode,
    string? ResponseMessage,
    int AttemptCount,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? CompletedAt,
    DateTime? BankProcessedAt);

public record AdminSuccessDto(
    Guid Id,
    Guid TransactionId,
    string HubReference,
    string? BankReference,
    string PayerAccount,
    string PayerName,
    string PayeeAccount,
    string PayeeName,
    decimal Amount,
    string Currency,
    string ResponseCode,
    DateTime TransactionCreatedAt,
    DateTime SuccessAt,
    DateTime? BankProcessedAt);

public record AdminSummaryDto(
    int Total, int Pending, int Unknown, int Success, int Failed,
    int SuccessRows, decimal SuccessAmount);
