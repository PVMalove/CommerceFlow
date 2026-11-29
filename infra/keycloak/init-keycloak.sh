#!/bin/sh
set -eu

KCADM="/opt/keycloak/bin/kcadm.sh"
KC_SERVER="http://keycloak:8080"
REALM="${KEYCLOAK_REALM:-productsflow}"

echo "[keycloak-init] Authenticating to ${KC_SERVER}..."
"${KCADM}" config credentials \
  --server "${KC_SERVER}" \
  --realm master \
  --user "${KEYCLOAK_ADMIN}" \
  --password "${KEYCLOAK_ADMIN_PASSWORD}"

echo "[keycloak-init] Relaxing sslRequired=NONE on realm '${REALM}' for local HTTP dev..."
"${KCADM}" update "realms/${REALM}" -s sslRequired=NONE

sync_secret() {
  client_id="$1"
  secret="$2"
  extra_args="${3:-}"
  if [ -z "${secret}" ]; then
    echo "[keycloak-init] Skipping ${client_id} (empty secret)"
    return
  fi

  cid=$("${KCADM}" get clients -r "${REALM}" -q "clientId=${client_id}" --fields id --format csv --noquotes | head -n 1 | tr -d '\r')
  if [ -z "${cid}" ]; then
    echo "[keycloak-init] WARNING: client '${client_id}' not found in realm '${REALM}'"
    return
  fi

  # shellcheck disable=SC2086
  "${KCADM}" update "clients/${cid}" -r "${REALM}" -s "secret=${secret}" ${extra_args}
  echo "[keycloak-init] Synced secret for client '${client_id}' (${cid})"
}

sync_secret "productsflow-web" "${KEYCLOAK_WEB_CLIENT_SECRET:-}" \
  "-s redirectUris=[\"${STOREFRONT_WEB_REDIRECT_URI:-http://localhost:8080/api/web/v1/auth/callback}\"] -s webOrigins=[\"${STOREFRONT_PUBLIC_ORIGIN:-http://localhost:8080}\"]"
sync_secret "productsflow-bff" "${KEYCLOAK_BFF_CLIENT_SECRET:-}"
sync_secret "catalog-api" "${KEYCLOAK_CATALOG_CLIENT_SECRET:-}"
sync_secret "order-api" "${KEYCLOAK_ORDER_CLIENT_SECRET:-}"
sync_secret "support-api" "${KEYCLOAK_SUPPORT_CLIENT_SECRET:-}"
sync_secret "identity-revocation" "${KEYCLOAK_REVOCATION_CLIENT_SECRET:-}"

echo "[keycloak-init] Done: all confidential clients synchronized."
