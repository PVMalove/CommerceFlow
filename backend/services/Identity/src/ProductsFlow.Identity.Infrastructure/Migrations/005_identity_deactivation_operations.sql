-- Install before starting the new C# Identity API and replacing the Identity worker.
BEGIN;

CREATE TABLE identity_deactivation_operations (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users (id),
    requested_at timestamptz NOT NULL,
    completed_at timestamptz,
    CONSTRAINT ck_identity_deactivation_operation_order CHECK (completed_at IS NULL OR completed_at >= requested_at)
);

-- Historical operations are reconstructed from retained Identity outbox events.
WITH requests AS (
    SELECT aggregate_id AS user_id, (payload->>'operation_id')::uuid AS id, occurred_at
    FROM outbox_messages
    WHERE event_type = 'user.deactivation_requested.v1'
      AND (payload->>'operation_id') ~* '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$'
), confirmations AS (
    SELECT aggregate_id AS user_id, (payload->>'operation_id')::uuid AS id, occurred_at
    FROM outbox_messages
    WHERE event_type = 'user.deactivated.v1'
      AND (payload->>'operation_id') ~* '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$'
)
INSERT INTO identity_deactivation_operations (id, user_id, requested_at, completed_at)
SELECT r.id, r.user_id, min(r.occurred_at),
       CASE WHEN min(c.occurred_at) IS NOT NULL THEN greatest(min(r.occurred_at), min(c.occurred_at)) END
FROM requests AS r
JOIN users AS account ON account.id = r.user_id
LEFT JOIN confirmations AS c ON c.id = r.id AND c.user_id = r.user_id
GROUP BY r.id, r.user_id;

-- An in-flight operation remains observable even if older outbox rows were archived.
INSERT INTO identity_deactivation_operations (id, user_id, requested_at)
SELECT pending_deactivation_id, id, updated_at
FROM users
WHERE pending_deactivation_id IS NOT NULL
ON CONFLICT (id) DO NOTHING;

COMMIT;
