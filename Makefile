# ==============================================================================
# ProductsFlow — Единый Makefile для групповых стеков Docker Compose, Kubernetes,
# Jenkins CI, автоудаляемых init/migrator задач (`run --rm`), .NET 10, Helm и k6.
#
# Группы (9 + loadtest, без суффикса `-1` в именах контейнеров `pf-*`):
#   infra, observability, identity, catalog, order, inventory, support, storefront, ci, loadtest
# ==============================================================================

SHELL := /usr/bin/env bash
.DEFAULT_GOAL := help

STACK_SH      := bash deploy/docker/scripts/stack.sh
BACKEND_DIR   := backend
SLN           := $(BACKEND_DIR)/ProductsFlow.sln
GROUP         ?= all
SVC           ?=
ENV           ?= dev
SITE_PORT     ?= 8888
K6_SCRIPT     ?= storefront.js
K6_VUS        ?= 25
K6_DURATION   ?= 5m

.PHONY: help env certs check-all k8s-check k8s-apply-group \
        dev-up dev-up-apis dev-up-infra dev-up-obs dev-up-group dev-up-ci ci-up ci-down \
        dev-init dev-migrate dev-ps dev-logs dev-logs-group dev-logs-svc dev-restart dev-restart-group dev-down dev-down-group dev-clean dev-urls \
        test-up test-up-apis test-up-group test-load test-ps test-logs test-down \
        prod-check prod-migrate prod-migrate-group prod-up prod-up-group prod-up-ci prod-ps prod-logs prod-down prod-down-group \
        build build-group dotnet-build test test-integration lint-helm site-serve \
        up up-all up-apis up-infra up-obs down clean ps logs loadtest urls

# ------------------------------------------------------------------------------
# Справка, окружение, сертификаты и полная валидация
# ------------------------------------------------------------------------------

help: ## Показать список всех команд
	@echo ""
	@echo "ProductsFlow — команды Make (группы: infra, observability, identity, catalog, order, inventory, support, storefront, ci):"
	@echo ""
	@grep -E '^[a-zA-Z0-9_-]+:.*?## .*$$' $(MAKEFILE_LIST) | \
		awk 'BEGIN {FS = ":.*?## "}; {printf "  \033[36m%-22s\033[0m %s\n", $$1, $$2}'
	@echo ""

env: ## Создать .env (dev) и .env.test из шаблонов, если отсутствуют
	@if [ ! -f .env ]; then cp .env.example .env && echo "Создан .env"; fi
	@if [ ! -f .env.test ]; then cp .env.test.example .env.test && echo "Создан .env.test"; fi

certs: ## Сгенерировать локальный dev/test TLS-сертификат для Keycloak HTTPS (:8443)
	@if [ ! -f infra/keycloak/certs/keycloak.crt ]; then \
		mkdir -p infra/keycloak/certs; \
		openssl req -x509 -newkey rsa:2048 -nodes -sha256 -days 365 \
			-keyout infra/keycloak/certs/keycloak.key \
			-out infra/keycloak/certs/keycloak.crt \
			-subj "/CN=keycloak" \
			-addext "subjectAltName=DNS:keycloak,DNS:localhost,IP:127.0.0.1"; \
		chmod 644 infra/keycloak/certs/keycloak.crt infra/keycloak/certs/keycloak.key; \
		echo "Создан dev TLS сертификат Keycloak."; \
	fi

check-all: env k8s-check ## Провалидировать все 10 DEV/TEST и 7 PROD Compose-групп + K8s/Jenkins YAML
	@$(STACK_SH) dev check all
	@$(STACK_SH) test check all
	@$(STACK_SH) prod check all

k8s-check: ## Проверить YAML синтаксис deploy/k8s/* и deploy/jenkins/casc/* (+ kustomize при наличии kubectl)
	@python3 -c "import glob, yaml; files = sorted(glob.glob('deploy/k8s/**/*.yaml', recursive=True) + glob.glob('deploy/jenkins/casc/*.yaml')); [list(yaml.safe_load_all(open(f))) for f in files]; print(f'OK: {len(files)} YAML manifests valid')"
	@if command -v kubectl >/dev/null 2>&1; then \
		for g in infra observability identity catalog order inventory support storefront ci; do \
			kubectl kustomize "deploy/k8s/groups/$$g" >/dev/null && echo "OK: kustomize group $$g"; \
		done; \
	fi

k8s-apply-group: ## Применить группу в Kubernetes: make k8s-apply-group GROUP=catalog ENV=dev
	@test "$(GROUP)" != "all" || (echo "Укажите GROUP=<group> (или примените deploy/k8s/overlays/$(ENV))" && exit 1)
	kubectl apply -f deploy/k8s/namespaces/namespaces.yaml
	kubectl apply -k "deploy/k8s/groups/$(GROUP)"

# ------------------------------------------------------------------------------
# DEV окружение (deploy/docker/groups/* + .env, имена контейнеров `pf-*`)
# ------------------------------------------------------------------------------

dev-up-infra: env certs ## [DEV] Поднять группу infra + init-задачи (--rm)
	$(STACK_SH) dev up infra

dev-up-obs: env ## [DEV] Поднять группу observability (LGTM)
	$(STACK_SH) dev up observability

dev-up-group: env certs ## [DEV] Поднять одну или несколько групп: make dev-up-group GROUP=catalog
	$(STACK_SH) dev up "$(GROUP)"

dev-up-apis: env certs ## [DEV] Поднять все группы в режиме API (infra + LGTM + БД + миграции + 6 API, без workers)
	$(STACK_SH) dev up-apis all
	@$(MAKE) dev-urls

dev-up: env certs ## [DEV] Поднять ВСЕ 8 активных групп (infra + LGTM + 6 доменов с API и workers)
	$(STACK_SH) dev up all
	@$(MAKE) dev-urls

ci-up: env ## [DEV] Поднять группу ci (Jenkins Controller с JCasC/DSL на http://localhost:8090)
	$(STACK_SH) dev up ci
	@echo "Jenkins UI: http://localhost:$${JENKINS_HTTP_PORT:-8090} (папка productsFlow/)"

ci-down: ## [DEV] Остановить группу ci (Jenkins)
	$(STACK_SH) dev down ci

dev-up-ci: ci-up ## [DEV] Алиас для ci-up

dev-init: env certs ## [DEV] Выполнить одноразовые init-задачи (--rm) для GROUP (по умолчанию all)
	$(STACK_SH) dev init "$(GROUP)"

dev-migrate: env ## [DEV] Выполнить одноразовые миграторы БД (--rm) для GROUP (по умолчанию all)
	$(STACK_SH) dev migrate "$(GROUP)"

dev-ps: ## [DEV] Статус контейнеров всех DEV-групп (или GROUP=catalog)
	$(STACK_SH) dev ps "$(GROUP)"

dev-logs-group: ## [DEV] Логи одной группы: make dev-logs-group GROUP=catalog [SVC=catalog-api]
	SVC="$(SVC)" $(STACK_SH) dev logs "$(GROUP)"

dev-logs: ## [DEV] Логи группы (укажите GROUP=catalog, по умолчанию storefront)
	$(STACK_SH) dev logs "$(if $(filter all,$(GROUP)),storefront,$(GROUP))"

dev-logs-svc: ## [DEV] Логи одного сервиса в группе: make dev-logs-svc GROUP=catalog SVC=catalog-api
	SVC="$(SVC)" $(STACK_SH) dev logs "$(if $(filter all,$(GROUP)),storefront,$(GROUP))"

dev-restart-group: ## [DEV] Перезапустить группу (или SVC внутри): make dev-restart-group GROUP=catalog
	SVC="$(SVC)" $(STACK_SH) dev restart "$(GROUP)"

dev-restart: dev-restart-group ## [DEV] Алиас для dev-restart-group

dev-down-group: ## [DEV] Остановить одну или несколько групп: make dev-down-group GROUP=catalog
	$(STACK_SH) dev down "$(GROUP)"

dev-down: ## [DEV] Остановить все 8 активных DEV-групп (тома сохраняются)
	$(STACK_SH) dev down all

dev-clean: ## [DEV] Полная очистка всех DEV-групп (контейнеры + тома + сеть)
	$(STACK_SH) dev clean all

dev-urls: ## [DEV] Показать адреса сервисов, групп и LGTM-дашбордов
	@echo ""
	@echo "=== DEV API (контейнеры pf-*, без -1) ==="
	@echo "  Storefront (BFF):          http://localhost:8080"
	@echo "  Identity / Catalog / Order:http://localhost:5001 / :5002 / :5003"
	@echo "  Inventory / Support / Web: http://localhost:5004 / :5005 / :5006"
	@echo "=== DEV Инфра & LGTM ==="
	@echo "  PostgreSQL (7 DBs):        127.0.0.1:5432..5438 (identity,catalog,order,saga,inventory,support,keycloak)"
	@echo "  Keycloak (HTTP / HTTPS):   http://localhost:8180 / https://localhost:8443"
	@echo "  RabbitMQ / Kafka UI / S3:  http://localhost:15672 / :8091 / :9001"
	@echo "  Grafana / Prom / Loki / T: http://localhost:3000 / :9090 / :3100 / :3200"
	@echo "  Jenkins (make ci-up):      http://localhost:8090"
	@echo ""

# ------------------------------------------------------------------------------
# TEST стенд (deploy/docker/groups/* + .env.test, порты 18080 / 15001-15006)
# ------------------------------------------------------------------------------

test-up-group: env certs ## [TEST] Поднять выбранные группы тестового стенда: make test-up-group GROUP=infra,identity,catalog
	$(STACK_SH) test up "$(GROUP)"

test-up-apis: env certs ## [TEST] Поднять тестовый стенд (API + LGTM, без workers)
	$(STACK_SH) test up-apis all
	@echo "TEST Storefront: http://localhost:18080 | TEST Grafana: http://localhost:13000"

test-up: env certs ## [TEST] Поднять полный тестовый стенд (все 8 групп + LGTM)
	$(STACK_SH) test up all
	@echo "TEST Storefront: http://localhost:18080 | TEST Grafana: http://localhost:13000"

test-load: env ## [TEST] Запустить k6 на тестовом стенде (--rm): make test-load K6_DURATION=5m K6_VUS=25
	K6_SCRIPT=$(K6_SCRIPT) K6_VUS=$(K6_VUS) K6_DURATION=$(K6_DURATION) $(STACK_SH) test loadtest

test-ps: ## [TEST] Статус контейнеров тестового стенда
	$(STACK_SH) test ps "$(GROUP)"

test-logs: ## [TEST] Логи группы тестового стенда: make test-logs GROUP=catalog
	SVC="$(SVC)" $(STACK_SH) test logs "$(if $(filter all,$(GROUP)),storefront,$(GROUP))"

test-down: ## [TEST] Остановить и полностью очистить тестовый стенд (-v)
	$(STACK_SH) test clean all

# ------------------------------------------------------------------------------
# PROD окружение (deploy/docker/prod/* + .env.prod)
# ------------------------------------------------------------------------------

prod-check: ## [PROD] Проверить .env.prod и все 7 production-групп
	@test -f .env.prod || (echo "Создайте .env.prod из .env.prod.example" && exit 1)
	@$(STACK_SH) prod check all

prod-migrate-group: prod-check ## [PROD] Прогнать мигратор выбранной группы (--rm): make prod-migrate-group GROUP=catalog
	$(STACK_SH) prod migrate "$(GROUP)"

prod-migrate: prod-check ## [PROD] Прогнать все 5 миграторов БД (--rm)
	$(STACK_SH) prod migrate all

prod-up-group: prod-check ## [PROD] Поднять production-группу: make prod-up-group GROUP=catalog
	$(STACK_SH) prod up "$(GROUP)"

prod-up: prod-check ## [PROD] Поднять все production-группы (immutable images, read-only, limits)
	$(STACK_SH) prod up all

prod-up-ci: prod-check ## [PROD] Поднять production-группы + Jenkins Controller (группа ci)
	$(STACK_SH) prod up all
	$(STACK_SH) prod up ci

prod-ps: ## [PROD] Статус production-контейнеров
	$(STACK_SH) prod ps "$(GROUP)"

prod-logs: ## [PROD] Логи production-группы: make prod-logs GROUP=storefront
	SVC="$(SVC)" $(STACK_SH) prod logs "$(if $(filter all,$(GROUP)),storefront,$(GROUP))"

prod-down-group: ## [PROD] Остановить production-группу: make prod-down-group GROUP=catalog
	$(STACK_SH) prod down "$(GROUP)"

prod-down: ## [PROD] Остановить все production-группы
	$(STACK_SH) prod down all

# ------------------------------------------------------------------------------
# Сборка образов, .NET 10 тесты, Helm lint, k6 на DEV и локальный сайт
# ------------------------------------------------------------------------------

build: env ## Собрать Docker-образы всех групп поочерёдно (без OOM BuildKit)
	$(STACK_SH) dev build all

build-group: env ## Собрать Docker-образы одной группы: make build-group GROUP=catalog
	$(STACK_SH) dev build "$(GROUP)"

loadtest: env ## [DEV] Запустить k6 против DEV Storefront (--rm): make loadtest K6_DURATION=5m K6_VUS=25
	K6_SCRIPT=$(K6_SCRIPT) K6_VUS=$(K6_VUS) K6_DURATION=$(K6_DURATION) $(STACK_SH) dev loadtest

dotnet-build: ## Собрать ProductsFlow.sln в Release с 0 предупреждений (-warnaserror)
	dotnet build $(SLN) -c Release -p:GenerateDocumentationFile=true -warnaserror

test: ## Запустить быстрые модульные, контрактные и архитектурные тесты (без Docker)
	dotnet test $(SLN) -c Release --filter "FullyQualifiedName!~IntegrationTests"

test-integration: ## Запустить интеграционные тесты Testcontainers (требует Docker)
	dotnet test $(SLN) -c Release --filter "FullyQualifiedName~IntegrationTests"

lint-helm: ## Проверить все 6 Helm-чартов (helm lint)
	@for chart in \
		$(BACKEND_DIR)/services/Storefront/helm/storefront \
		$(BACKEND_DIR)/services/Identity/helm/identity \
		$(BACKEND_DIR)/services/Catalog/helm/catalog \
		$(BACKEND_DIR)/services/Order/helm/order \
		$(BACKEND_DIR)/services/Inventory/helm/inventory \
		$(BACKEND_DIR)/services/Support/helm/support; do \
		echo "Linting $$chart ..."; \
		helm lint "$$chart"; \
	done

site-serve: ## Локальный предпросмотр сайта документации (41 глава) на http://localhost:8888
	python3 -m http.server $(SITE_PORT) --directory site

# Короткие алиасы совместимости (делегируют в dev)
up: dev-up
up-all: dev-up
up-apis: dev-up-apis
up-infra: dev-up-infra
up-obs: dev-up-obs
down: dev-down
clean: dev-clean
ps: dev-ps
logs: dev-logs
urls: dev-urls
