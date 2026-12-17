-- =====================================================================
-- Payment Hub - key management tables (add-on for an EXISTING payment_hub database)
--
-- Run this in pgAdmin Query Tool on the payment_hub database.
-- It only ADDS three tables; nothing that already exists is changed or deleted.
-- It is safe to run more than once.
-- =====================================================================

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

-- Quick checks:
-- SELECT * FROM hub_api_keys;
-- SELECT id, bank_provider_id, key_hint, status FROM bank_api_keys;   -- ciphertext is never shown in the UI
-- SELECT * FROM key_audit_logs ORDER BY occurred_at DESC;
