#!/usr/bin/env bash
# ==============================================================================
# ProductsFlow — Единый оркестратор групповых Docker Compose стеков (DEV / TEST / PROD)
#
# Группы (порядок зависимостей):
#   DEV / TEST: infra, observability, identity, catalog, order, inventory, support, storefront
#               (+ опциональные: ci, loadtest)
#   PROD:       identity, catalog, order, inventory, support, storefront (+ опциональная: ci)
#
# Использование:
#   deploy/docker/scripts/stack.sh <dev|test|prod> <action> [all | group1,group2,...]
#
# Действия (action):
#   up          — поднять БД/инфру, выполнить init/migrate (--rm), запустить API + workers
#   up-apis     — поднять БД/инфру, выполнить init/migrate (--rm), запустить только API (без workers)
#   up-base     — поднять только базовые сервисы/БД группы (без API/workers)
#   init        — выполнить только одноразовые init-задачи (--rm)
#   migrate     — выполнить только одноразовые миграторы (--rm)
#   down        — остановить и удалить контейнеры (тома сохраняются)
#   clean       — полная очистка контейнеров и томов (`down -v`)
#   restart     — перезапустить контейнеры выбранных групп (или SVC=<service>)
#   ps          — показать таблицу всех контейнеров по группам
#   logs        — следить за логами группы (или SVC=<service>)
#   build       — последовательно собрать Docker-образы выбранных групп (без OOM)
#   check       — провалидировать синтаксис всех Compose-файлов выбранных групп
#   loadtest    — запустить k6 (`10-loadtest.compose.yml`) с автоудалением `--rm`
# ==============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/../../.." && pwd)"

ENV_NAME="${1:?Usage: $0 <dev|test|prod> <action> [groups]}"
ACTION="${2:?Usage: $0 <dev|test|prod> <action> [groups]}"
GROUPS_ARG="${3:-all}"

case "${ENV_NAME}" in
  dev)
    ENV_FILE="${ENV_FILE:-${ROOT_DIR}/.env}"
    COMPOSE_DIR="${ROOT_DIR}/deploy/docker/groups"
    SUFFIX=".compose.yml"
    DEFAULT_GROUPS=(infra observability identity catalog order inventory support storefront)
    ALL_CHECK_GROUPS=(infra observability identity catalog order inventory support storefront ci loadtest)
    DEFAULT_NETWORK="productsflow-net"
    DEFAULT_GROUP_PREFIX="productsflow"
    DEFAULT_CONTAINER_PREFIX="pf"
    ;;
  test)
    ENV_FILE="${ENV_FILE:-${ROOT_DIR}/.env.test}"
    COMPOSE_DIR="${ROOT_DIR}/deploy/docker/groups"
    SUFFIX=".compose.yml"
    DEFAULT_GROUPS=(infra observability identity catalog order inventory support storefront)
    ALL_CHECK_GROUPS=(infra observability identity catalog order inventory support storefront ci loadtest)
    DEFAULT_NETWORK="productsflow-test-net"
    DEFAULT_GROUP_PREFIX="productsflow-test"
    DEFAULT_CONTAINER_PREFIX="pf-test"
    ;;
  prod)
    if [[ "${ACTION}" == "check" && ! -f "${ENV_FILE:-${ROOT_DIR}/.env.prod}" ]]; then
      ENV_FILE="${ROOT_DIR}/.env.prod.example"
    else
      ENV_FILE="${ENV_FILE:-${ROOT_DIR}/.env.prod}"
    fi
    COMPOSE_DIR="${ROOT_DIR}/deploy/docker/prod"
    SUFFIX=".prod.yml"
    DEFAULT_GROUPS=(identity catalog order inventory support storefront)
    ALL_CHECK_GROUPS=(identity catalog order inventory support storefront ci)
    DEFAULT_NETWORK="productsflow-prod-net"
    DEFAULT_GROUP_PREFIX="productsflow-prod"
    DEFAULT_CONTAINER_PREFIX="pf-prod"
    ;;
  *)
    echo "ERROR: Неизвестное окружение '${ENV_NAME}'. Ожидается: dev | test | prod" >&2
    exit 1
    ;;
esac

if [[ ! -f "${ENV_FILE}" ]]; then
  echo "ERROR: Файл окружения не найден: ${ENV_FILE}" >&2
  exit 1
fi

read_env_var() {
  local key="$1"
  grep -E "^${key}=" "${ENV_FILE}" | tail -n 1 | cut -d'=' -f2- || true
}

NETWORK_NAME="${NETWORK_NAME:-$(read_env_var NETWORK_NAME)}"
NETWORK_NAME="${NETWORK_NAME:-${DEFAULT_NETWORK}}"
COMPOSE_GROUP_PREFIX="${COMPOSE_GROUP_PREFIX:-$(read_env_var COMPOSE_GROUP_PREFIX)}"
COMPOSE_GROUP_PREFIX="${COMPOSE_GROUP_PREFIX:-${DEFAULT_GROUP_PREFIX}}"
CONTAINER_PREFIX="${CONTAINER_PREFIX:-$(read_env_var CONTAINER_PREFIX)}"
CONTAINER_PREFIX="${CONTAINER_PREFIX:-${DEFAULT_CONTAINER_PREFIX}}"

export ENV_FILE NETWORK_NAME COMPOSE_GROUP_PREFIX CONTAINER_PREFIX
unset COMPOSE_PROJECT_NAME

dc_group() {
  local g="$1"
  shift
  local file
  file="$(group_file "${g}")"
  docker compose -p "${COMPOSE_GROUP_PREFIX}-${g}" -f "${file}" --env-file "${ENV_FILE}" "$@"
}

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

resolve_groups() {
  local raw="$1"
  if [[ "${raw}" == "all" ]]; then
    if [[ "${ACTION}" == "check" ]]; then
      printf '%s\n' "${ALL_CHECK_GROUPS[@]}"
    else
      printf '%s\n' "${DEFAULT_GROUPS[@]}"
    fi
  else
    IFS=',' read -r -a parsed <<< "${raw}"
    printf '%s\n' "${parsed[@]}"
  fi
}

ensure_network() {
  if ! docker network inspect "${NETWORK_NAME}" >/dev/null 2>&1; then
    echo ">>> Создание общей Docker-сети '${NETWORK_NAME}'..."
    docker network create "${NETWORK_NAME}" >/dev/null
  fi
}

has_base_services() {
  case "$1" in
    infra|observability|identity|catalog|order|inventory|support|ci) return 0 ;;
    *) return 1 ;;
  esac
}

has_app_services() {
  case "$1" in
    identity|catalog|order|inventory|support|storefront) return 0 ;;
    *) return 1 ;;
  esac
}

has_bootstrap() {
  case "$1" in
    infra|identity|catalog|order|inventory|support) return 0 ;;
    *) return 1 ;;
  esac
}

group_build_services() {
  case "$1" in
    identity)   echo "identity-migrator identity-api identity-outbox-worker identity-keycloak-worker" ;;
    catalog)    echo "catalog-migrator catalog-api catalog-owner-worker catalog-outbox-worker catalog-search-worker catalog-readmodel-worker" ;;
    order)      echo "order-migrator order-api order-outbox-worker order-saga-worker" ;;
    inventory)  echo "inventory-migrator inventory-api inventory-outbox-worker inventory-saga-worker inventory-readmodel-worker" ;;
    support)    echo "support-migrator support-api support-ticket-worker support-telegram-worker support-web" ;;
    storefront) echo "storefront-api" ;;
    ci)         echo "jenkins" ;;
    *)          echo "" ;;
  esac
}

ALL_PROFILES=(--profile apis --profile workers --profile voice --profile init --profile migrate)

mapfile -t TARGET_GROUPS < <(resolve_groups "${GROUPS_ARG}")

case "${ACTION}" in
  check)
    for g in "${TARGET_GROUPS[@]}"; do
      file="$(group_file "${g}")"
      if [[ "${ENV_NAME}" == "prod" ]]; then
        dc_group "${g}" --profile migrate config -q
      else
        dc_group "${g}" "${ALL_PROFILES[@]}" config -q
      fi
      echo "OK: [${ENV_NAME}] ${file#${ROOT_DIR}/}"
    done
    ;;

  up|up-apis|up-base)
    ensure_network
    for g in "${TARGET_GROUPS[@]}"; do
      echo "=== [${ENV_NAME}] Группа: ${COMPOSE_GROUP_PREFIX}-${g} (${ACTION}) ==="
      if [[ "${ENV_NAME}" == "prod" ]]; then
        dc_group "${g}" up -d --pull always
        continue
      fi

      if [[ "${g}" == "ci" ]]; then
        dc_group "${g}" up -d --build
        continue
      fi

      if has_base_services "${g}"; then
        dc_group "${g}" up -d --wait
      fi

      if [[ "${ACTION}" != "up-base" ]] && has_bootstrap "${g}"; then
        bash "${SCRIPT_DIR}/bootstrap-group.sh" "${ENV_NAME}" "${g}" all
      fi

      if [[ "${ACTION}" == "up" ]] && has_app_services "${g}"; then
        dc_group "${g}" --profile workers up -d
      elif [[ "${ACTION}" == "up-apis" ]] && has_app_services "${g}"; then
        dc_group "${g}" --profile apis up -d
      fi
    done
    ;;

  init)
    ensure_network
    for g in "${TARGET_GROUPS[@]}"; do
      if has_bootstrap "${g}"; then
        bash "${SCRIPT_DIR}/bootstrap-group.sh" "${ENV_NAME}" "${g}" init
      fi
    done
    ;;

  migrate)
    ensure_network
    for g in "${TARGET_GROUPS[@]}"; do
      if has_bootstrap "${g}"; then
        bash "${SCRIPT_DIR}/bootstrap-group.sh" "${ENV_NAME}" "${g}" migrate
      fi
    done
    ;;

  down|clean)
    DOWN_FLAGS=(--remove-orphans)
    if [[ "${ACTION}" == "clean" ]]; then
      DOWN_FLAGS+=(-v)
    fi
    # Останавливаем в обратном порядке зависимостей
    for (( idx=${#TARGET_GROUPS[@]}-1 ; idx>=0 ; idx-- )); do
      g="${TARGET_GROUPS[idx]}"
      echo "=== [${ENV_NAME}] Остановка группы: ${COMPOSE_GROUP_PREFIX}-${g} (${ACTION}) ==="
      if [[ "${ENV_NAME}" == "prod" ]]; then
        dc_group "${g}" --profile migrate down "${DOWN_FLAGS[@]}"
      else
        dc_group "${g}" "${ALL_PROFILES[@]}" down "${DOWN_FLAGS[@]}"
      fi
    done
    if [[ "${ACTION}" == "clean" && "${GROUPS_ARG}" == "all" ]]; then
      docker network rm "${NETWORK_NAME}" >/dev/null 2>&1 || true
    fi
    ;;

  ps)
    for g in "${TARGET_GROUPS[@]}"; do
      out="$(dc_group "${g}" "${ALL_PROFILES[@]}" ps -a 2>/dev/null || true)"
      if [[ -n "${out}" ]]; then
        echo "--- [${COMPOSE_GROUP_PREFIX}-${g}] ---"
        echo "${out}"
      fi
    done
    ;;

  restart)
    for g in "${TARGET_GROUPS[@]}"; do
      if [[ -n "${SVC:-}" ]]; then
        dc_group "${g}" "${ALL_PROFILES[@]}" restart "${SVC}"
      else
        dc_group "${g}" "${ALL_PROFILES[@]}" restart
      fi
    done
    ;;

  logs)
    if [[ "${#TARGET_GROUPS[@]}" -ne 1 ]]; then
      echo "ERROR: Для 'logs' укажите ровно одну группу (например: GROUP=catalog)." >&2
      exit 1
    fi
    g="${TARGET_GROUPS[0]}"
    if [[ -n "${SVC:-}" ]]; then
      dc_group "${g}" "${ALL_PROFILES[@]}" logs -f --tail=200 "${SVC}"
    else
      dc_group "${g}" "${ALL_PROFILES[@]}" logs -f --tail=150
    fi
    ;;

  build)
    for g in "${TARGET_GROUPS[@]}"; do
      services="$(group_build_services "${g}")"
      for svc in ${services}; do
        echo "=== [${ENV_NAME}/${g}] Building ${svc} ==="
        DOCKER_BUILDKIT=1 dc_group "${g}" --profile workers --profile migrate build "${svc}"
      done
    done
    ;;

  loadtest)
    ensure_network
    dc_group loadtest run --rm k6
    ;;

  *)
    echo "ERROR: Неизвестное действие '${ACTION}'." >&2
    exit 1
    ;;
esac
