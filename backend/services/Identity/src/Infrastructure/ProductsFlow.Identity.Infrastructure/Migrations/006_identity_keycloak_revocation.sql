-- Stop older Identity workers and apply before starting the two-barrier protocol.
BEGIN;

CREATE TABLE identity_keycloak_links (
    user_id uuid PRIMARY KEY REFERENCES users (id),
    issuer text NOT NULL CHECK (issuer <> ''),
    subject uuid NOT NULL CHECK (subject <> '00000000-0000-0000-0000-000000000000'),
    UNIQUE (issuer, subject)
);

ALTER TABLE identity_deactivation_operations
    ADD COLUMN catalog_committed_at timestamptz,
    ADD COLUMN keycloak_revoked_at timestamptz,
    ADD COLUMN keycloak_issuer text,
    ADD COLUMN keycloak_subject uuid,
    ADD COLUMN keycloak_lease_id uuid,
    ADD COLUMN keycloak_next_attempt_at timestamptz,
    ADD COLUMN keycloak_attempts integer NOT NULL DEFAULT 0,
    ADD COLUMN keycloak_failure text,
    ADD CONSTRAINT ck_identity_keycloak_target
        CHECK ((keycloak_issuer IS NULL) = (keycloak_subject IS NULL)) NOT VALID,
    ADD CONSTRAINT ck_identity_deactivation_both_barriers
        CHECK (completed_at IS NULL OR (catalog_committed_at IS NOT NULL AND keycloak_revoked_at IS NOT NULL))
        NOT VALID;

COMMIT;
