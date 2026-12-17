using System.Net;
using System.Net.Http.Json;
using PaymentHub.Contracts;
using PaymentHub.Domain;

namespace PaymentHub.Services;

public enum BankCallOutcome
{
    Responded,      // 200 with a valid 0210 body (APPROVED or DECLINED)
    Unauthorized,   // 401/403: bank rejected our X-Bank-Api-Key, nothing was processed
    Rejected,       // 400/409/other 4xx: bank refused the request, nothing was processed
    NotFound,       // 404: bank has no record of this idempotency key (or no such endpoint)
    Unknown         // timeout, network error, 5xx: bank MAY or MAY NOT have processed it
}

public record BankCallResult(
    BankCallOutcome Outcome,
    BankProcessResponse? Response = null,
    int? HttpStatus = null,
    string? Error = null);

public class BankClient(HttpClient http, ILogger<BankClient> logger)
{
    // apiKey is the plain X-Bank-Api-Key, already resolved (and decrypted) by KeyManagementService.
    public Task<BankCallResult> ProcessAsync(
        BankProvider bank, BankProcessRequest request, Guid idempotencyKey, string apiKey, CancellationToken ct)
    {
        var msg = new HttpRequestMessage(HttpMethod.Post, BuildUri(bank, "/api/v1/transactions/process"))
        {
            Content = JsonContent.Create(request)
        };
        AddHeaders(msg, apiKey, idempotencyKey);
        return SendAsync(msg, bank, ct);
    }

    public Task<BankCallResult> GetStatusAsync(
        BankProvider bank, Guid idempotencyKey, string apiKey, CancellationToken ct)
    {
        var msg = new HttpRequestMessage(HttpMethod.Get, BuildUri(bank, $"/api/v1/transactions/{idempotencyKey}"));
        AddHeaders(msg, apiKey, idempotencyKey);
        return SendAsync(msg, bank, ct);
    }

    private static Uri BuildUri(BankProvider bank, string path) => new(new Uri(bank.BaseUrl), path);

    private static void AddHeaders(HttpRequestMessage msg, string apiKey, Guid idempotencyKey)
    {
        msg.Headers.Add("X-Bank-Api-Key", apiKey);
        msg.Headers.Add("X-Idempotency-Key", idempotencyKey.ToString());
    }

    private async Task<BankCallResult> SendAsync(HttpRequestMessage msg, BankProvider bank, CancellationToken ct)
    {
        using var _ = msg;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(bank.TimeoutSeconds));

        try
        {
            using var resp = await http.SendAsync(msg, timeout.Token);
            var status = (int)resp.StatusCode;

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new(BankCallOutcome.Unauthorized, HttpStatus: status, Error: await ReadError(resp, timeout.Token));

            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new(BankCallOutcome.NotFound, HttpStatus: status);

            if (status >= 500)
                return new(BankCallOutcome.Unknown, HttpStatus: status, Error: $"Bank returned HTTP {status}");

            if (!resp.IsSuccessStatusCode)
                return new(BankCallOutcome.Rejected, HttpStatus: status, Error: await ReadError(resp, timeout.Token));

            var body = await resp.Content.ReadFromJsonAsync<BankProcessResponse>(timeout.Token);
            if (body is null || string.IsNullOrEmpty(body.Status))
                return new(BankCallOutcome.Unknown, HttpStatus: status, Error: "Empty or invalid bank response body");

            return new(BankCallOutcome.Responded, body, status);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Bank {Bank} timed out after {Sec}s", bank.Code, bank.TimeoutSeconds);
            return new(BankCallOutcome.Unknown, Error: $"Timeout after {bank.TimeoutSeconds}s");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Network error calling bank {Bank}", bank.Code);
            return new(BankCallOutcome.Unknown, Error: ex.Message);
        }
    }

    private static async Task<string> ReadError(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var err = await resp.Content.ReadFromJsonAsync<BankErrorResponse>(ct);
            return err?.Code is null ? $"HTTP {(int)resp.StatusCode}" : $"{err.Code}: {err.Message}";
        }
        catch
        {
            return $"HTTP {(int)resp.StatusCode}";
        }
    }
}
