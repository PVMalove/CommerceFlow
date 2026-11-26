-- Run as its own migration outside an explicit transaction.
CREATE INDEX CONCURRENTLY ix_identity_keycloak_revocation_due
    ON identity_deactivation_operations ((COALESCE(keycloak_next_attempt_at, requested_at)), id)
    WHERE completed_at IS NULL AND keycloak_revoked_at IS NULL;
