-- Apply before starting Identity API and Worker with Keycloak link provisioning and reconciliation.
BEGIN;

ALTER TABLE identity_keycloak_links
    ADD COLUMN created_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN created_by uuid REFERENCES users (id),
    ADD COLUMN verified_at timestamptz;

CREATE TABLE identity_keycloak_reconciliations (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users (id),
    requested_at timestamptz NOT NULL,
    completed_at timestamptz,
    outcome text,
    keycloak_issuer text,
    keycloak_subject uuid,
    keycloak_lease_id uuid,
    keycloak_next_attempt_at timestamptz,
    keycloak_attempts integer NOT NULL DEFAULT 0,
    keycloak_failure text,
    CONSTRAINT ck_identity_reconciliation_target
        CHECK ((keycloak_issuer IS NULL) = (keycloak_subject IS NULL)),
    CONSTRAINT ck_identity_reconciliation_outcome
        CHECK ((completed_at IS NULL AND outcome IS NULL)
            OR (completed_at IS NOT NULL
                AND outcome IN ('in_sync', 'revoked', 'keycloak_disabled_drift')
                AND completed_at >= requested_at))
);

COMMIT;
