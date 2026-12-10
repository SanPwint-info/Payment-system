# Core Bank API Contract

## Endpoint

`POST http://localhost:8081/api/v1/transactions/process`

## Request Headers

| Header | Required | Description |
|---|---|---|
| `X-Bank-Api-Key` | Yes | The Hub's API key (plaintext). Shared privately, never committed to Git. |
| `X-Idempotency-Key` | Yes | A UUID v4 created once per payment. Reuse the same value on every retry of that payment. |
| `Content-Type` | Yes | `application/json` |

## Request Body

```json
{
  "messageType": "0200",
  "hubReference": "HUB-TXN-7F3A9C",
  "payer": {
    "accountNumber": "0012345678",
    "name": "Jane Doe"
  },
  "payee": {
    "accountNumber": "0087654321",
    "name": "Acme Supplies"
  },
  "amount": {
    "value": "125000",
    "currency": "MMK"
  }
}
```

Rules:
- `messageType` must be `"0200"`.
- `amount.value` must be a positive whole number string (no decimals).
- `amount.currency` must be `"MMK"`.
- The payee is recorded in the request but is not credited yet.

## Responses

### Approved (HTTP 200)

```json
{
  "messageType": "0210",
  "idempotencyKey": "9b2e4c1a-5d7f-4e8a-b3c2-1f0e9d8c7b6a",
  "status": "APPROVED",
  "responseCode": "00",
  "responseMessage": "Approved",
  "bankReference": "BNK-20261210-a021bdee",
  "amount": { "value": "125000", "currency": "MMK" },
  "processedAt": "2026-12-10T03:30:35.4196133+00:00"
}
```

### Declined (HTTP 200)

A decline is a successful call. Check `status`, not the HTTP code.

```json
{
  "messageType": "0210",
  "idempotencyKey": "11111111-2222-3333-4444-555555555555",
  "status": "DECLINED",
  "responseCode": "51",
  "responseMessage": "Insufficient funds",
  "bankReference": null,
  "amount": { "value": "1000000", "currency": "MMK" },
  "processedAt": "2026-12-10T03:36:17.3682274+00:00"
}
```

### Error Responses

| HTTP | `code` | Meaning |
|---|---|---|
| 400 | `INVALID_REQUEST` | Missing or invalid `X-Idempotency-Key`, wrong `messageType`, or invalid amount. |
| 401 | `INVALID_API_KEY` | Missing or wrong `X-Bank-Api-Key`. Nothing was processed. |

Error bodies have `"status": "ERROR"` and no `amount` or `bankReference` field.

## Response Codes

| `responseCode` | `status` | Meaning |
|---|---|---|
| `00` | APPROVED | Approved |
| `51` | DECLINED | Insufficient funds |
| `12` | DECLINED | Invalid transaction (currency is not MMK) |
| `14` | DECLINED | Invalid account (payer not found) |

## How the Hub Should Handle Results

| Result | Hub status | Action |
|---|---|---|
| `status: APPROVED` | Success | Show success to the user |
| `status: DECLINED` | Failed | Show failure with the response message |
| HTTP 401 | Failed | Show failure and alert the team (configuration problem) |
| HTTP 400 | Failed | Show failure and log the request (Hub bug) |
| Timeout or no response | Pending | Retry with the same `X-Idempotency-Key`. Do not create a new key. |

## Idempotency

- Sending the same `X-Idempotency-Key` again returns the first answer and does not debit the account a second time.
- If the Hub's retry uses the same key but a different body, the Bank still returns the first answer.

## Test Setup (Local Only)

- Test API key: `<ask the Bank developer>`
- Test payer account: `0012345678` (starts with 500,000 MMK)
- Test payee account: `0087654321`
- Balances reset when the Bank restarts.

## Known Limits

- In-memory storage: balances and idempotency records are lost on restart.
- Only the payer is debited. The payee is not credited.
- No status-check endpoint yet.
- No webhooks or request signing yet.