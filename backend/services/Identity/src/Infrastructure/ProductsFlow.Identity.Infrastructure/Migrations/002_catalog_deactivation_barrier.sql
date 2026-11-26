-- Apply after 001_initial.sql, before starting the new Identity processes.
BEGIN;
ALTER TABLE users
    ADD COLUMN pending_deactivation_id uuid,
    ADD COLUMN version bigint NOT NULL DEFAULT 0,
    ADD CONSTRAINT ck_users_pending_deactivation
        CHECK (pending_deactivation_id IS NULL OR (NOT is_active AND NOT is_deleted)) NOT VALID;
ALTER TABLE outbox_messages ADD COLUMN lease_id uuid;
COMMIT;

ALTER TABLE users VALIDATE CONSTRAINT ck_users_pending_deactivation;
