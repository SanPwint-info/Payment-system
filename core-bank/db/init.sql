CREATE TYPE transaction_status AS ENUM ('PENDING', 'SUCCESS', 'FAILED', 'UNKNOWN');

CREATE TABLE bank_providers (
    id                   UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    provider_name        VARCHAR(100) NOT NULL UNIQUE,
    base_url             VARCHAR(500) NOT NULL,
    -- Hub needs the plaintext key to call the Bank. Store only a reference
    -- to a secrets manager entry (Vault, AWS Secrets Manager, etc.), never the key.
    api_key_secret_ref   VARCHAR(255) NOT NULL,
    -- SHA-256 hash of the Bank's key to the Hub, used to verify webhook callbacks.
    webhook_key_hash     CHAR(64),
    is_active            BOOLEAN NOT NULL DEFAULT TRUE,
    created_at           TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE transactions (
    id                   UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    idempotency_key      UUID NOT NULL UNIQUE,
    provider_id          UUID NOT NULL REFERENCES bank_providers(id),
    payer_account        VARCHAR(34) NOT NULL,
    payee_account        VARCHAR(34) NOT NULL,
    amount               NUMERIC(18,2) NOT NULL CHECK (amount > 0),
    currency             CHAR(3) NOT NULL,
    status               transaction_status NOT NULL DEFAULT 'PENDING',
    bank_reference       VARCHAR(64),
    response_code        CHAR(2),
    failure_reason       VARCHAR(255),
    attempt_count        INT NOT NULL DEFAULT 0,
    created_at           TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at           TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX ix_transactions_status_updated ON transactions (status, updated_at);