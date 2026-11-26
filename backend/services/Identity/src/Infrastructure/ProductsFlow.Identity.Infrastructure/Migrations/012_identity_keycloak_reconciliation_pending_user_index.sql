-- Run as its own migration outside an explicit transaction.
CREATE UNIQUE INDEX CONCURRENTLY ux_identity_keycloak_reconciliation_pending_user
    ON identity_keycloak_reconciliations (user_id)
    WHERE completed_at IS NULL;
