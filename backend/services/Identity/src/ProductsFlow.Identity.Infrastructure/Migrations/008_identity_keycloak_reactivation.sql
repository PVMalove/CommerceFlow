-- Apply before starting Identity API and Worker with coordinated Keycloak reactivation.
BEGIN;

ALTER TABLE users
    ADD COLUMN pending_reactivation_id uuid,
    ADD CONSTRAINT ck_users_pending_reactivation
        CHECK (pending_reactivation_id IS NULL
            OR (NOT is_active AND NOT is_deleted AND pending_deactivation_id IS NULL))
        NOT VALID;

CREATE TABLE identity_reactivation_operations (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users (id),
    requested_at timestamptz NOT NULL,
    keycloak_enabled_at timestamptz,
    completed_at timestamptz,
    keycloak_issuer text,
    keycloak_subject uuid,
    keycloak_lease_id uuid,
    keycloak_next_attempt_at timestamptz,
    keycloak_attempts integer NOT NULL DEFAULT 0,
    keycloak_failure text,
    CONSTRAINT ck_identity_reactivation_target
        CHECK ((keycloak_issuer IS NULL) = (keycloak_subject IS NULL)),
    CONSTRAINT ck_identity_reactivation_order
        CHECK (completed_at IS NULL OR (keycloak_enabled_at IS NOT NULL
            AND completed_at >= requested_at AND completed_at >= keycloak_enabled_at))
);

COMMIT;

ALTER TABLE users VALIDATE CONSTRAINT ck_users_pending_reactivation;
