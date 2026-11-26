-- Run as its own migration outside an explicit transaction.
CREATE INDEX CONCURRENTLY ix_users_pending_deactivation
    ON users (pending_deactivation_id)
    WHERE pending_deactivation_id IS NOT NULL;
