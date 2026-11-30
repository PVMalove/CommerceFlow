#!/usr/bin/env bash
# ==============================================================================
# ProductsFlow — Запуск одноразовых init и migrator задач для выбранной группы
# через `docker compose run --rm --no-deps` (контейнеры удаляются автоматически,
# не оставляя мусора `Exited (0)` в `docker ps -a`).
#
# Использование:
#   deploy/docker/scripts/bootstrap-group.sh <dev|test|prod> <group> [init|migrate|all]
# ==============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/../../.." && pwd)"

ENV_NAME="${1:?Usage: $0 <dev|test|prod> <group> [init|migrate|all]}"
GROUP="${2:?Usage: $0 <dev|test|prod> <group> [init|migrate|all]}"
MODE="${3:-all}"

case "${ENV_NAME}" in
  dev)
    ENV_FILE="${ENV_FILE:-${ROOT_DIR}/.env}"
    COMPOSE_DIR="${ROOT_DIR}/deploy/docker/groups"
    SUFFIX=".compose.yml"
    ;;
  test)
    ENV_FILE="${ENV_FILE:-${ROOT_DIR}/.env.test}"
    COMPOSE_DIR="${ROOT_DIR}/deploy/docker/groups"
    SUFFIX=".compose.yml"
    ;;
  prod)
    ENV_FILE="${ENV_FILE:-${ROOT_DIR}/.env.prod}"
    COMPOSE_DIR="${ROOT_DIR}/deploy/docker/prod"
    SUFFIX=".prod.yml"
    ;;
  *)
    echo "ERROR: Неизвестное окружение '${ENV_NAME}'. Ожидается: dev | test | prod" >&2
    exit 1
    ;;
esac

group_file() {
  case "$1" in
    infra)         echo "${COMPOSE_DIR}/01-infra${SUFFIX}" ;;
    observability) echo "${COMPOSE_DIR}/02-observability${SUFFIX}" ;;
    identity)      echo "${COMPOSE_DIR}/03-identity${SUFFIX}" ;;
    catalog)       echo "${COMPOSE_DIR}/04-catalog${SUFFIX}" ;;
    order)         echo "${COMPOSE_DIR}/05-order${SUFFIX}" ;;
    inventory)     echo "${COMPOSE_DIR}/06-inventory${SUFFIX}" ;;
    support)       echo "${COMPOSE_DIR}/07-support${SUFFIX}" ;;
    storefront)    echo "${COMPOSE_DIR}/08-storefront${SUFFIX}" ;;
    ci)            echo "${COMPOSE_DIR}/09-ci${SUFFIX}" ;;
    loadtest)      echo "${COMPOSE_DIR}/10-loadtest${SUFFIX}" ;;
    *)
      echo "ERROR: Неизвестная группа '$1'" >&2
      return 1
      ;;
  esac
}

COMPOSE_FILE="$(group_file "${GROUP}")"
if [[ ! -f "${COMPOSE_FILE}" ]]; then
  echo ">>> [${ENV_NAME}/${GROUP}] Файл ${COMPOSE_FILE} не существует — пропуск."
  exit 0
fi

unset COMPOSE_PROJECT_NAME
GROUP_PROJECT_NAME="${COMPOSE_GROUP_PREFIX:-productsflow}-${GROUP}"
DC=(docker compose -p "${GROUP_PROJECT_NAME}" -f "${COMPOSE_FILE}" --env-file "${ENV_FILE}")

run_ephemeral() {
  local profile="$1"
  local service="$2"
  echo ">>> [${ENV_NAME}/${GROUP}] Запуск одноразовой задачи '${service}' (--rm)..."
  "${DC[@]}" --profile "${profile}" run --rm --no-deps "${service}"
}

if [[ "${MODE}" == "init" || "${MODE}" == "all" ]]; then
  if [[ "${ENV_NAME}" != "prod" ]]; then
    case "${GROUP}" in
      infra)
        run_ephemeral init kafka-init
        run_ephemeral init minio-init
        ;;
      identity)
        run_ephemeral init keycloak-init
        ;;
      catalog)
        run_ephemeral init mssql-init
        ;;
    esac
  fi
fi

if [[ "${MODE}" == "migrate" || "${MODE}" == "all" ]]; then
  case "${GROUP}" in
    identity)  run_ephemeral migrate identity-migrator ;;
    catalog)   run_ephemeral migrate catalog-migrator ;;
    order)     run_ephemeral migrate order-migrator ;;
    inventory) run_ephemeral migrate inventory-migrator ;;
    support)   run_ephemeral migrate support-migrator ;;
  esac
fi

echo ">>> [${ENV_NAME}/${GROUP}] Bootstrap (${MODE}) завершён."
