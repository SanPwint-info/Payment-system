-- =====================================================================
-- Payment Hub - database setup for pgAdmin (local PostgreSQL, no Docker)
--
-- BEFORE running this script:
--   1. Create an empty database named  payment_hub  in pgAdmin.
--   2. Open Query Tool ON that database (not on "postgres") and run this file.
--
-- Tables created:
--   bank_providers       banks the Hub can talk to
--   temp_transactions    EVERY payment (PENDING / UNKNOWN / SUCCESS / FAILED)
--   success_transactions copy of each payment the bank APPROVED
--   admin_users          admin accounts (the app creates the first one at startup)
--   hub_api_keys         keys the bank uses to call the Hub (hash only)
--   bank_api_keys        keys the Hub uses to call the bank (encrypted)
--   key_audit_logs       history of every key action
-- =====================================================================


-- ---------------------------------------------------------------------
-- 1) bank_providers
-- ---------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS bank_providers (
    id                            SERIAL        PRIMARY KEY,
    code                          VARCHAR(20)   NOT NULL UNIQUE,   -- e.g. CBANK (sent from the pay page)
    name                          VARCHAR(100)  NOT NULL,
    base_url                      VARCHAR(255)  NOT NULL,          -- e.g. http://localhost:8081
    -- Fallback only: name of the configuration key holding the X-Bank-Api-Key we SEND to the bank.
    -- Once an admin stores an encrypted key under "API Keys", that key is used instead.
    outbound_api_key_config_name  VARCHAR(100)  NOT NULL,
    timeout_seconds               INT           NOT NULL DEFAULT 15,
    is_active                     BOOLEAN       NOT NULL DEFAULT TRUE,
    created_at                    TIMESTAMPTZ   NOT NULL DEFAULT now()
);

INSERT INTO bank_providers (code, name, base_url, outbound_api_key_config_name)
VALUES ('CBANK', 'Core Bank', 'http://localhost:8081', 'BankKeys:CBANK')
ON CONFLICT (code) DO NOTHING;


-- ---------------------------------------------------------------------
-- 2) temp_transactions  (working table: stores ALL transactions)
-- ---------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS temp_transactions (
    id                 UUID           PRIMARY KEY,
    idempotency_key    UUID           NOT NULL UNIQUE,     -- same key is reused on every retry
    hub_reference      VARCHAR(30)    NOT NULL UNIQUE,
    bank_provider_id   INT            NOT NULL REFERENCES bank_providers (id),

    payer_account      VARCHAR(34)    NOT NULL,
    payer_name         VARCHAR(140)   NOT NULL,
    payee_account      VARCHAR(34)    NOT NULL,
    payee_name         VARCHAR(140)   NOT NULL,
    amount             NUMERIC(18,2)  NOT NULL CHECK (amount > 0),
    currency           CHAR(3)        NOT NULL,
    purpose            VARCHAR(140),

    status             VARCHAR(10)    NOT NULL
                       CHECK (status IN ('PENDING', 'SUCCESS', 'FAILED', 'UNKNOWN')),
    mti                CHAR(4),                            -- bank messageType, e.g. 0210
    response_code      VARCHAR(10),                        -- 00, 51, 12, 14 ... or H401 / H400 (Hub-side)
    response_message   VARCHAR(255),
    bank_reference     VARCHAR(40),                        -- reference issued by the bank
    bank_processed_at  TIMESTAMPTZ,                        -- processedAt reported by the bank

    attempt_count      INT            NOT NULL DEFAULT 0,
    last_attempt_at    TIMESTAMPTZ,
    created_at         TIMESTAMPTZ    NOT NULL DEFAULT now(),   -- transaction created
    updated_at         TIMESTAMPTZ    NOT NULL DEFAULT now(),   -- last change of any kind
    completed_at       TIMESTAMPTZ                              -- became SUCCESS or FAILED
);

CREATE INDEX IF NOT EXISTS ix_temp_transactions_status_created
    ON temp_transactions (status, created_at);
CREATE INDEX IF NOT EXISTS ix_temp_transactions_created
    ON temp_transactions (created_at DESC);


-- ---------------------------------------------------------------------
-- 3) success_transactions  (only payments approved by the bank)
--    The app inserts a row here in the SAME database transaction that sets
--    temp_transactions.status = 'SUCCESS'. UNIQUE(transaction_id) makes a
--    duplicate row impossible.
-- ---------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS success_transactions (
    id                      UUID           PRIMARY KEY,
    transaction_id          UUID           NOT NULL UNIQUE REFERENCES temp_transactions (id),
    idempotency_key         UUID           NOT NULL UNIQUE,
    hub_reference           VARCHAR(30)    NOT NULL UNIQUE,
    bank_provider_id        INT            NOT NULL REFERENCES bank_providers (id),

    payer_account           VARCHAR(34)    NOT NULL,
    payer_name              VARCHAR(140)   NOT NULL,
    payee_account           VARCHAR(34)    NOT NULL,
    payee_name              VARCHAR(140)   NOT NULL,
    amount                  NUMERIC(18,2)  NOT NULL CHECK (amount > 0),
    currency                CHAR(3)        NOT NULL,
    purpose                 VARCHAR(140),

    bank_reference          VARCHAR(40),
    response_code           VARCHAR(10)    NOT NULL,
    response_message        VARCHAR(255),
    bank_processed_at       TIMESTAMPTZ,

    transaction_created_at  TIMESTAMPTZ    NOT NULL,       -- when the payment was created
    success_at              TIMESTAMPTZ    NOT NULL,       -- when the status became SUCCESS
    recorded_at             TIMESTAMPTZ    NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_success_transactions_success_at
    ON success_transactions (success_at DESC);


-- ---------------------------------------------------------------------
-- 4) admin_users
--    Leave this table EMPTY. On first start the app creates the admin from
--    AdminSeed:Username / AdminSeed:Password (user-secrets) and stores only
--    a password hash.
-- ---------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS admin_users (
    id             SERIAL        PRIMARY KEY,
    username       VARCHAR(50)   NOT NULL UNIQUE,          -- stored lower-case
    password_hash  VARCHAR(255)  NOT NULL,
    is_active      BOOLEAN       NOT NULL DEFAULT TRUE,
    created_at     TIMESTAMPTZ   NOT NULL DEFAULT now(),
    last_login_at  TIMESTAMPTZ
);


-- ---------------------------------------------------------------------
-- hub_api_keys: keys issued TO a bank so it can call the Hub (X-Hub-Api-Key).
-- Only the SHA-256 hash is stored. The plain key is shown once, when it is created.
-- ---------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS hub_api_keys (
    id                  SERIAL        PRIMARY KEY,
    bank_provider_id    INT           NOT NULL REFERENCES bank_providers (id),
    label               VARCHAR(100),
    key_prefix          VARCHAR(12)   NOT NULL,            -- first characters, to recognise a key in the UI
    key_hash            CHAR(64)      NOT NULL UNIQUE,     -- SHA-256 hex of the full key
    status              VARCHAR(10)   NOT NULL DEFAULT 'ACTIVE'
                        CHECK (status IN ('ACTIVE', 'REVOKED')),
    created_at          TIMESTAMPTZ   NOT NULL DEFAULT now(),
    created_by          VARCHAR(50)   NOT NULL,
    expires_at          TIMESTAMPTZ,                       -- set by rotation = end of the grace period
    revoked_at          TIMESTAMPTZ,
    revoked_by          VARCHAR(50),
    last_used_at        TIMESTAMPTZ,
    replaced_by_key_id  INT           REFERENCES hub_api_keys (id)   -- the key that replaced this one
);

-- ---------------------------------------------------------------------
-- bank_api_keys: the key the Hub SENDS to the bank (X-Bank-Api-Key).
-- The Hub must be able to read it, so it is stored ENCRYPTED (AES-256-GCM).
-- The master key lives in user-secrets (Kms:MasterKey), never in this database.
-- ---------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS bank_api_keys (
    id                SERIAL        PRIMARY KEY,
    bank_provider_id  INT           NOT NULL REFERENCES bank_providers (id),
    key_ciphertext    TEXT          NOT NULL,              -- "v1.<base64(nonce|tag|ciphertext)>"
    key_hint          VARCHAR(12)   NOT NULL,              -- masked tail, e.g. ****a1b2
    status            VARCHAR(10)   NOT NULL DEFAULT 'ACTIVE'
                      CHECK (status IN ('ACTIVE', 'RETIRED', 'REVOKED')),
    created_at        TIMESTAMPTZ   NOT NULL DEFAULT now(),
    created_by        VARCHAR(50)   NOT NULL,
    retired_at        TIMESTAMPTZ,
    last_used_at      TIMESTAMPTZ
);

-- At most ONE active key per bank.
CREATE UNIQUE INDEX IF NOT EXISTS ux_bank_api_keys_one_active
    ON bank_api_keys (bank_provider_id) WHERE status = 'ACTIVE';

-- ---------------------------------------------------------------------
-- key_audit_logs: who did what to which key, and when. Never contains key material.
-- ---------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS key_audit_logs (
    id                BIGSERIAL     PRIMARY KEY,
    occurred_at       TIMESTAMPTZ   NOT NULL DEFAULT now(),
    actor             VARCHAR(50)   NOT NULL,              -- admin username
    action            VARCHAR(40)   NOT NULL,              -- HUB_KEY_ISSUED, HUB_KEY_ROTATED, ...
    key_type          VARCHAR(10)   NOT NULL CHECK (key_type IN ('HUB', 'BANK')),
    key_id            INT,
    bank_provider_id  INT           REFERENCES bank_providers (id),
    details           VARCHAR(255),
    ip_address        VARCHAR(45)
);

CREATE INDEX IF NOT EXISTS ix_key_audit_logs_time ON key_audit_logs (occurred_at DESC);


-- ---------------------------------------------------------------------
-- Quick checks (run them separately after the app has handled some payments)
-- ---------------------------------------------------------------------
-- SELECT * FROM bank_providers;
-- SELECT hub_reference, status, bank_reference, created_at, completed_at
--   FROM temp_transactions ORDER BY created_at DESC;
-- SELECT hub_reference, bank_reference, transaction_created_at, success_at
--   FROM success_transactions ORDER BY success_at DESC;
-- SELECT username, is_active, last_login_at FROM admin_users;
