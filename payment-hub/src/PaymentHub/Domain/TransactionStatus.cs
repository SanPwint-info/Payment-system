namespace PaymentHub.Domain;

public static class TransactionStatus
{
    public const string Pending = "PENDING";   // saved, bank call not finished yet
    public const string Success = "SUCCESS";   // bank APPROVED (code 00)
    public const string Failed  = "FAILED";    // bank DECLINED, or bank definitely did not process it
    public const string Unknown = "UNKNOWN";   // timeout / 5xx: bank MAY have processed it -> must verify

    public static bool IsFinal(string status) => status is Success or Failed;
}
