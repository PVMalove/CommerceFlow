-- Run as its own migration outside an explicit transaction.
CREATE INDEX CONCURRENTLY ix_identity_keycloak_reconciliation_due
    ON identity_keycloak_reconciliations ((COALESCE(keycloak_next_attempt_at, requested_at)), id)
    WHERE completed_at IS NULL;
