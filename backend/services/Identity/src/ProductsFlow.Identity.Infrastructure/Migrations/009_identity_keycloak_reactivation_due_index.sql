-- Run as its own migration outside an explicit transaction.
CREATE INDEX CONCURRENTLY ix_identity_keycloak_reactivation_due
    ON identity_reactivation_operations ((COALESCE(keycloak_next_attempt_at, requested_at)), id)
    WHERE completed_at IS NULL AND keycloak_enabled_at IS NULL;
