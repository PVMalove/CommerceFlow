#!/usr/bin/env bash
# ==============================================================================
# Запускает одноразовые init и migrator контейнеры через `docker compose run --rm`,
# благодаря чему каждый контейнер АВТОМАТИЧЕСКИ УДАЛЯЕТСЯ сразу после отработки
# (никакого мусора `Exited (0)` в `docker ps -a`).
#
# Использование:
#   ./scripts/compose-bootstrap.sh <compose-file> <env-file> [init|migrate|all]
# ==============================================================================
set -euo pipefail

COMPOSE_FILE="${1:?Usage: $0 <compose-file> <env-file> [init|migrate|all]}"
ENV_FILE="${2:?Usage: $0 <compose-file> <env-file> [init|migrate|all]}"
MODE="${3:-all}"

DC=(docker compose -f "${COMPOSE_FILE}" --env-file "${ENV_FILE}")

run_ephemeral() {
  local profile="$1"
  local service="$2"
  echo ">>> [${COMPOSE_FILE}] Запуск одноразовой задачи '${service}' (будет удалена после завершения)..."
  "${DC[@]}" --profile "${profile}" run --rm --no-deps "${service}"
}

if [[ "${MODE}" == "init" || "${MODE}" == "all" ]]; then
  run_ephemeral init mssql-init
  run_ephemeral init kafka-init
  run_ephemeral init minio-init
  run_ephemeral init keycloak-init
fi

if [[ "${MODE}" == "migrate" || "${MODE}" == "all" ]]; then
  run_ephemeral migrate identity-migrator
  run_ephemeral migrate catalog-migrator
  run_ephemeral migrate order-migrator
  run_ephemeral migrate inventory-migrator
  run_ephemeral migrate support-migrator
fi

echo ">>> Все одноразовые задачи (${MODE}) выполнены успешно и контейнеры автоматически удалены."
