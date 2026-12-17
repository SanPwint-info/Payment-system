using System.ComponentModel.DataAnnotations;
using PaymentHub.Domain;

namespace PaymentHub.Contracts;

// ===== Contract between the Payment Hub UI and the Payment Hub API =====

public class CreatePaymentRequest
{
    [Required, StringLength(20)] public string BankCode { get; set; } = "";
    [Required, StringLength(34)] public string PayerAccount { get; set; } = "";
    [Required, StringLength(140)] public string PayerName { get; set; } = "";
    [Required, StringLength(34)] public string PayeeAccount { get; set; } = "";
    [Required, StringLength(140)] public string PayeeName { get; set; } = "";

    [Range(typeof(decimal), "0.01", "9999999999999999.99")]
    public decimal Amount { get; set; }

    [Required, RegularExpression("^[A-Z]{3}$")] public string Currency { get; set; } = "MMK";
    [StringLength(140)] public string? Purpose { get; set; }
}

public record PaymentResponse(
    Guid Id,
    Guid IdempotencyKey,
    string HubReference,
    string Status,
    string? ResponseCode,
    string? ResponseMessage,
    string? BankReference,
    decimal Amount,
    string Currency,
    string PayerAccount,
    string PayeeAccount,
    DateTime CreatedAt,
    DateTime? CompletedAt)
{
    public static PaymentResponse From(PaymentTransaction t) => new(
        t.Id, t.IdempotencyKey, t.HubReference, t.Status, t.ResponseCode, t.ResponseMessage,
        t.BankReference, t.Amount, t.Currency, t.PayerAccount, t.PayeeAccount,
        t.CreatedAt, t.CompletedAt);
}
