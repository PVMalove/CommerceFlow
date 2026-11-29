-- Миграция 002: версия корзины (cart_version) и метаданные BFF checkout v2 в idempotency_keys.
-- Идемпотентная миграция для существующих и новых баз данных order-service.

ALTER TABLE carts
    ADD COLUMN IF NOT EXISTS cart_version uuid NOT NULL DEFAULT gen_random_uuid();

ALTER TABLE idempotency_keys
    ADD COLUMN IF NOT EXISTS key_uuid uuid NULL,
    ADD COLUMN IF NOT EXISTS fingerprint_format smallint NOT NULL DEFAULT 1,
    ADD COLUMN IF NOT EXISTS request_fingerprint_v2 text NULL,
    ADD COLUMN IF NOT EXISTS fingerprint_key_version text NULL,
    ADD COLUMN IF NOT EXISTS tenant_id text NULL,
    ADD COLUMN IF NOT EXISTS compacted_at timestamptz NULL;

UPDATE idempotency_keys
SET key_uuid = key::uuid
WHERE key_uuid IS NULL
  AND key ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$';

CREATE UNIQUE INDEX IF NOT EXISTS uq_idempotency_keys_user_key_uuid
    ON idempotency_keys (user_id, key_uuid)
    WHERE key_uuid IS NOT NULL;
