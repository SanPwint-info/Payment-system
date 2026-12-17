# Payment Hub - Architecture

## 1. Flow

```mermaid
sequenceDiagram
    autonumber
    actor C as Customer
    participant H as Payment Hub
    participant DB as PostgreSQL
    participant B as Core Bank
    actor A as Admin

    C->>H: POST /api/payments (X-Idempotency-Key)
    H->>DB: INSERT temp_transactions (PENDING)
    H->>B: POST /api/v1/transactions/process (X-Bank-Api-Key, X-Idempotency-Key)

    alt 401 invalid API key
        B-->>H: 401 INVALID_API_KEY (nothing processed)
        H->>DB: status = FAILED, code H401
    else APPROVED (00)
        B-->>H: 200 0210 APPROVED + bankReference
        H->>DB: ONE DB transaction: temp_transactions = SUCCESS + INSERT success_transactions
    else DECLINED (51 / 12 / 14)
        B-->>H: 200 0210 DECLINED
        H->>DB: status = FAILED
    else Timeout / no response
        H->>DB: status = UNKNOWN (never FAILED: the bank may have debited)
        loop Reconciler every 30 s (max 3 sends)
            H->>B: re-send with the SAME idempotency key
            B-->>H: first answer replayed, no second debit
            H->>DB: SUCCESS or FAILED
        end
    end

    C->>H: GET /api/payments/{id} (poll)
    H-->>C: Success / Failed / Processing

    A->>H: POST /api/admin/login (cookie session)
    A->>H: GET /api/admin/transactions (admin only)
    H-->>A: all transactions
```

## 2. Tables (created manually in pgAdmin, see `db/pgadmin-setup.sql`)

| Table | Purpose |
|---|---|
| `bank_providers` | Banks, base URL, name of the config key that holds the outbound API key |
| `temp_transactions` | Every payment with `created_at`, `updated_at`, `completed_at`, `bank_reference`, `bank_processed_at` |
| `success_transactions` | One row per bank-approved payment, with `transaction_created_at` and `success_at` |
| `admin_users` | Admin accounts, password stored as a PBKDF2 hash |
| `hub_api_keys` | Keys the bank uses to call the Hub. Hash only, with expiry (rotation) and revoke |
| `bank_api_keys` | Keys the Hub uses to call the bank. Stored encrypted (AES-256-GCM) |
| `key_audit_logs` | Who issued / rotated / revoked / replaced which key, and when |

## 3. Endpoints

| Endpoint | Access |
|---|---|
| `POST /api/payments` | Public (customer) |
| `GET /api/payments/{id}` | Public, random GUID id |
| `POST /api/admin/login`, `POST /api/admin/logout`, `GET /api/admin/me` | Login: public + rate limited; others: admin |
| `GET /api/admin/transactions` | Admin only |
| `GET /api/admin/success-transactions` | Admin only |
| `GET /api/admin/summary` | Admin only |
| `GET/POST /api/admin/keys/...` | Admin only: issue, rotate, revoke keys; read the audit log |
| `POST /api/v1/webhooks/bank` | Bank (X-Hub-Api-Key); needs an ACTIVE, non-expired Hub key |

## 4. Bank contract

The Core Bank's own `api-contract.md` is the source of truth for the Hub <-> Bank messages.

## 5. Key management

| Key | Direction | Stored as | Why |
|---|---|---|---|
| Hub key (`X-Hub-Api-Key`) | Bank -> Hub | SHA-256 hash | The Hub only has to *check* it |
| Bank key (`X-Bank-Api-Key`) | Hub -> Bank | AES-256-GCM ciphertext | The Hub has to *send* it, so a hash is useless |
| Master key (`Kms:MasterKey`) | decrypts bank keys | user-secrets / env var | Kept outside the database on purpose |

- **Issue:** the plain Hub key is returned once and cannot be recovered.
- **Rotate:** a new key is issued; the old one keeps working until the grace period ends (0-168 h).
- **Revoke:** takes effect immediately.
- **Bank key replace:** the old key is retired; only one key per bank is active.
- Each action is written to `key_audit_logs` in the same database transaction as the change itself.
- If a bank has stored keys but none is active, the Hub does NOT fall back to user-secrets.
