using System.Net.Http.Json;
using PaymentHub.Domain;

namespace PaymentHub.Services;

public record BankBalanceResult(string Account, bool Ok, string? Balance, string? Currency, string? Error);

public class BankBalanceService(IHttpClientFactory factory, KeyManagementService keys)
{
    public async Task<BankBalanceResult> GetBalanceAsync(BankProvider bank, string account, CancellationToken ct)
    {
        var apiKey = await keys.GetBankApiKeyAsync(bank);
        if (string.IsNullOrEmpty(apiKey))
            return new BankBalanceResult(account, false, null, null, "No usable bank API key.");

        var client = factory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(bank.TimeoutSeconds);

        using var req = new HttpRequestMessage(HttpMethod.Get,
            new Uri(new Uri(bank.BaseUrl), $"/api/v1/accounts/{Uri.EscapeDataString(account)}/balance"));
        req.Headers.Add("X-Bank-Api-Key", apiKey);

        try
        {
            using var res = await client.SendAsync(req, ct);
            var body = await res.Content.ReadFromJsonAsync<BalanceBody>(cancellationToken: ct);

            if (!res.IsSuccessStatusCode || body is null)
                return new BankBalanceResult(account, false, null, null, $"Bank returned {(int)res.StatusCode}");

            return new BankBalanceResult(account, true, body.Balance, body.Currency, null);
        }
        catch (Exception ex)
        {
            // Bank is down or too slow: show "unavailable" instead of breaking the admin page.
            return new BankBalanceResult(account, false, null, null, ex.Message);
        }
    }

    private sealed record BalanceBody(string AccountNumber, string Currency, string Balance, string Status);
}