using System.Globalization;
using System.Security.Cryptography;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

const string Currency = "MMK";

var expectedKeyHash = builder.Configuration["BankApiKeyHash"]
    ?? throw new InvalidOperationException("BankApiKeyHash is missing in appsettings.json");

// In-memory accounts loaded from appsettings.json (account number -> balance in MMK)
var accounts = new Dictionary<string, decimal>();
foreach (var item in builder.Configuration.GetSection("Accounts").GetChildren())
    accounts[item.Key] = decimal.Parse(item.Value!, CultureInfo.InvariantCulture);

// In-memory idempotency store: idempotency key -> response already given
var processed = new Dictionary<string, BankResponse>();
var sync = new object();

// ---- TEST SIMULATION (testing only; keep Enabled=false for real checks) ----
var sim = builder.Configuration.GetSection("Simulation");
var simEnabled = sim.GetValue("Enabled", false);
var simApproved = sim.GetValue("ApprovedPercent", 60);
var simDeclined = sim.GetValue("DeclinedPercent", 20);
var simBadRequest = sim.GetValue("BadRequestPercent", 10);
var simServerError = sim.GetValue("ServerErrorPercent", 5);
var simTimeoutSeconds = sim.GetValue("TimeoutSeconds", 20);

app.MapPost("/api/v1/transactions/process", async (HttpRequest http, ProcessRequest req) =>
{
    // 1. Check the API key
    if (!http.Headers.TryGetValue("X-Bank-Api-Key", out var rawKey) ||
        !IsValidKey(rawKey.ToString(), expectedKeyHash))
    {
        return Results.Json(new
        {
            messageType = "0210",
            status = "ERROR",
            code = "INVALID_API_KEY",
            message = "API key is missing or invalid."
        }, statusCode: 401);
    }

    // 2. Check the idempotency key
    if (!http.Headers.TryGetValue("X-Idempotency-Key", out var idemHeader) ||
        !Guid.TryParse(idemHeader.ToString(), out var idempotencyKey))
    {
        return Results.BadRequest(new
        {
            messageType = "0210",
            status = "ERROR",
            code = "INVALID_REQUEST",
            message = "X-Idempotency-Key must be a UUID."
        });
    }

    // 3. Check the message type
    if (req.MessageType != "0200")
        return Results.BadRequest(new { status = "ERROR", code = "INVALID_REQUEST", message = "messageType must be 0200." });

    // 4. Check the amount: positive whole kyat
    if (!decimal.TryParse(req.Amount.Value, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var amount) || amount <= 0 || amount != decimal.Truncate(amount))
    {
        return Results.BadRequest(new { status = "ERROR", code = "INVALID_REQUEST", message = "Amount must be a positive whole number of MMK." });
    }

    // 5. Replay: a retry always gets the same answer, never a new random one
    lock (sync)
    {
        if (processed.TryGetValue(idempotencyKey.ToString(), out var earlier))
            return Results.Ok(earlier);
    }

    // 6. Simulation: pick a random outcome for this new request
    if (simEnabled)
    {
        var roll = Random.Shared.Next(100);
        var outcome = roll < simApproved ? "APPROVED"
            : roll < simApproved + simDeclined ? "DECLINED"
            : roll < simApproved + simDeclined + simBadRequest ? "BAD_REQUEST"
            : roll < simApproved + simDeclined + simBadRequest + simServerError ? "SERVER_ERROR"
            : "TIMEOUT";

        Console.WriteLine($"[SIM] {outcome} for {idempotencyKey}");

        if (outcome == "BAD_REQUEST")
            return Results.BadRequest(new { status = "ERROR", code = "INVALID_REQUEST", message = "Simulated bad request" });

        if (outcome == "SERVER_ERROR")
            return Results.StatusCode(500);

        if (outcome == "TIMEOUT")
        {
            await Task.Delay(TimeSpan.FromSeconds(simTimeoutSeconds));
            return Results.StatusCode(500);
        }

        if (outcome == "DECLINED")
        {
            var declined = Declined(idempotencyKey, "51", "Insufficient funds", req.Amount, DateTimeOffset.UtcNow);
            lock (sync) { processed[idempotencyKey.ToString()] = declined; }
            return Results.Ok(declined);
        }

        // APPROVED: continue to the real processing below
    }

    // 7. Real decision: approve or decline by balance, then store the answer
    lock (sync)
    {
        if (processed.TryGetValue(idempotencyKey.ToString(), out var previous))
            return Results.Ok(previous);

        var response = Decide(req, amount, idempotencyKey);
        processed[idempotencyKey.ToString()] = response;
        return Results.Ok(response);
    }
});

app.MapGet("/api/v1/transactions/{idempotencyKey:guid}", (HttpRequest http, Guid idempotencyKey) =>
{
    if (!http.Headers.TryGetValue("X-Bank-Api-Key", out var rawKey) ||
        !IsValidKey(rawKey.ToString(), expectedKeyHash))
    {
        return Results.Json(new
        {
            messageType = "0210",
            status = "ERROR",
            code = "INVALID_API_KEY",
            message = "API key is missing or invalid."
        }, statusCode: 401);
    }

    lock (sync)
    {
        if (processed.TryGetValue(idempotencyKey.ToString(), out var previous))
            return Results.Ok(previous);
    }

    return Results.Json(new
    {
        messageType = "0210",
        status = "ERROR",
        code = "TRANSACTION_NOT_FOUND",
        message = "No transaction for this idempotency key."
    }, statusCode: 404);
});

BankResponse Decide(ProcessRequest req, decimal amount, Guid idempotencyKey)
{
    var now = DateTimeOffset.UtcNow;

    if (!string.Equals(req.Amount.Currency, Currency, StringComparison.OrdinalIgnoreCase))
        return Declined(idempotencyKey, "12", "Invalid transaction: only MMK is supported", req.Amount, now);

    if (!accounts.TryGetValue(req.Payer.AccountNumber, out var balance))
        return Declined(idempotencyKey, "14", "Invalid account", req.Amount, now);

    if (balance < amount)
        return Declined(idempotencyKey, "51", "Insufficient funds", req.Amount, now);

    // Pay: debit the payer only. No credit to the payee.
    accounts[req.Payer.AccountNumber] = balance - amount;

    return new BankResponse(
        MessageType: "0210",
        IdempotencyKey: idempotencyKey.ToString(),
        Status: "APPROVED",
        ResponseCode: "00",
        ResponseMessage: "Approved",
        BankReference: $"BNK-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8]}",
        Amount: new Money(amount.ToString("0", CultureInfo.InvariantCulture), Currency),
        ProcessedAt: now);
}

static BankResponse Declined(Guid key, string code, string message, Money amount, DateTimeOffset now) =>
    new("0210", key.ToString(), "DECLINED", code, message, null, amount, now);

static bool IsValidKey(string key, string expectedHash)
{
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
    return CryptographicOperations.FixedTimeEquals(
        Encoding.UTF8.GetBytes(hash),
        Encoding.UTF8.GetBytes(expectedHash));
}
// GET /api/v1/accounts/{accountNumber}/balance
// Read-only. Requires X-Bank-Api-Key, same as the payment endpoints.
app.MapGet("/api/v1/accounts/{accountNumber}/balance", (HttpRequest http, string accountNumber) =>
{
    if (!http.Headers.TryGetValue("X-Bank-Api-Key", out var rawKey) ||
        !IsValidKey(rawKey.ToString(), expectedKeyHash))
    {
        return Results.Json(new
        {
            messageType = "0210",
            status = "ERROR",
            code = "INVALID_API_KEY",
            message = "API key is missing or invalid."
        }, statusCode: 401);
    }

    lock (sync)
    {
        if (!accounts.TryGetValue(accountNumber, out var balance))
        {
            return Results.Json(new
            {
                status = "ERROR",
                code = "INVALID_ACCOUNT",
                message = "Account not found."
            }, statusCode: 404);
        }

        return Results.Ok(new
        {
            accountNumber,
            currency = Currency,
            balance = balance.ToString("0", CultureInfo.InvariantCulture),
            status = "OK"
        });
    }
});
app.Run();

// Request and response shapes
public sealed record Party(string AccountNumber, string Name);
public sealed record Money(string Value, string Currency);

public sealed record ProcessRequest(
    string MessageType,
    string HubReference,
    Party Payer,
    Party Payee,
    Money Amount);

public sealed record BankResponse(
    string MessageType,
    string IdempotencyKey,
    string Status,
    string ResponseCode,
    string ResponseMessage,
    string? BankReference,
    Money Amount,
    DateTimeOffset ProcessedAt);