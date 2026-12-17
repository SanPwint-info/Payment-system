namespace PaymentHub.Domain;

public class BankProvider
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaseUrl { get; set; } = "";

    // Fallback only: configuration key (e.g. "BankKeys:CBANK") holding the X-Bank-Api-Key.
    // Used until an admin stores an encrypted key for this bank under "API Keys".
    public string OutboundApiKeyConfigName { get; set; } = "";

    public int TimeoutSeconds { get; set; } = 15;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}
