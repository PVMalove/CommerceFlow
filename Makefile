# ==============================================================================
# ProductsFlow — Единый Makefile для DEV, TEST и PROD окружений,
# автоудаляемых init/migrator задач (`run --rm`), .NET 10, Helm, k6 и сайта.
# ==============================================================================

SHELL := /usr/bin/env bash
.DEFAULT_GOAL := help

DEV_COMPOSE   := docker compose -f docker-compose.dev.yml --env-file .env
TEST_COMPOSE  := docker compose -f docker-compose.test.yml --env-file .env.test
PROD_COMPOSE  := docker compose -f docker-compose.prod.yml --env-file .env.prod

ALL_PROFILES  := --profile apis --profile workers --profile obs --profile voice --profile ci --profile init --profile migrate --profile loadtest
BACKEND_DIR   := backend
SLN           := $(BACKEND_DIR)/ProductsFlow.sln
SVC           ?= storefront-api
SITE_PORT     ?= 8888
K6_SCRIPT     ?= storefront.js
K6_VUS        ?= 25
K6_DURATION   ?= 5m

.PHONY: help env certs check-all \
        dev-up dev-up-apis dev-up-infra dev-up-obs dev-up-ci dev-init dev-migrate dev-ps dev-logs dev-logs-svc dev-restart dev-down dev-clean dev-urls \
        test-up test-up-apis test-load test-ps test-logs test-down \
        prod-check prod-migrate prod-up prod-up-ci prod-ps prod-logs prod-down \
        build build-svc dotnet-build test test-integration lint-helm site-serve \
        up up-all up-apis up-infra up-obs down clean ps logs loadtest urls

# ------------------------------------------------------------------------------
# Справка, окружение и сертификаты
# ------------------------------------------------------------------------------

help: ## Показать список всех команд
	@echo ""
	@echo "ProductsFlow — команды Make (DEV / TEST / PROD):"
	@echo ""
	@grep -E '^[a-zA-Z0-9_-]+:.*?## .*$$' $(MAKEFILE_LIST) | \
		awk 'BEGIN {FS = ":.*?## "}; {printf "  \033[36m%-20s\033[0m %s\n", $$1, $$2}'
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

check-all: env ## Провалидировать синтаксис всех 3 окружений (dev, test, prod + ci)
	@$(DEV_COMPOSE) --profile workers --profile obs --profile ci --profile init --profile migrate config -q
	@echo "OK: docker-compose.dev.yml (+ ci)"
	@$(TEST_COMPOSE) --profile workers --profile obs --profile init --profile migrate --profile loadtest config -q
	@echo "OK: docker-compose.test.yml"
	@docker compose -f docker-compose.prod.yml --env-file .env.prod.example --profile migrate --profile ci config -q
	@echo "OK: docker-compose.prod.yml (+ ci)"

# ------------------------------------------------------------------------------
# DEV окружение (docker-compose.dev.yml + .env)
# Все init и migrator контейнеры запускаются с `--rm` и удаляются автоматически!
# ------------------------------------------------------------------------------

dev-up-infra: env certs ## [DEV] Поднять инфраструктуру + выполнить init-задачи (с автоудалением)
	$(DEV_COMPOSE) up -d --wait
	bash scripts/compose-bootstrap.sh docker-compose.dev.yml .env init

dev-up-obs: env ## [DEV] Поднять LGTM-стек Observability (OTel, Prometheus, Loki, Tempo, Grafana)
	$(DEV_COMPOSE) --profile obs up -d

dev-up-ci: env ## [DEV] Поднять опциональный локальный Jenkins (http://localhost:8090)
	$(DEV_COMPOSE) --profile ci up -d --build
	@echo "Jenkins UI: http://localhost:$${JENKINS_HTTP_PORT:-8090}"
	@echo "Начальный пароль: docker exec $$(docker ps -qf name=jenkins) cat /var/jenkins_home/secrets/initialAdminPassword"

dev-init: env certs ## [DEV] Выполнить одноразовые init-задачи (MSSQL, Kafka, MinIO, Keycloak) с автоудалением
	bash scripts/compose-bootstrap.sh docker-compose.dev.yml .env init

dev-migrate: env ## [DEV] Выполнить все 5 миграторов БД с автоудалением контейнеров
	bash scripts/compose-bootstrap.sh docker-compose.dev.yml .env migrate

dev-up-apis: dev-up-infra dev-migrate ## [DEV] Поднять infra + миграции (--rm) + 6 API + Support Web
	$(DEV_COMPOSE) --profile apis up -d
	@$(MAKE) dev-urls

dev-up: dev-up-infra dev-migrate ## [DEV] Поднять ВЕСЬ dev-проект (infra + 6 API + все воркеры + LGTM)
	$(DEV_COMPOSE) --profile workers --profile obs up -d
	@$(MAKE) dev-urls

dev-ps: ## [DEV] Статус всех контейнеров dev-стенда
	$(DEV_COMPOSE) $(ALL_PROFILES) ps -a

dev-logs: ## [DEV] Логи dev-стенда (follow)
	$(DEV_COMPOSE) $(ALL_PROFILES) logs -f --tail=100

dev-logs-svc: ## [DEV] Логи одного сервиса: make dev-logs-svc SVC=storefront-api
	$(DEV_COMPOSE) $(ALL_PROFILES) logs -f --tail=200 $(SVC)

dev-restart: ## [DEV] Перезапустить сервис: make dev-restart SVC=order-api
	$(DEV_COMPOSE) $(ALL_PROFILES) restart $(SVC)

dev-down: ## [DEV] Остановить dev-стенд (тома сохраняются)
	$(DEV_COMPOSE) $(ALL_PROFILES) down --remove-orphans

dev-clean: ## [DEV] Полная очистка dev-стенда (контейнеры + тома)
	$(DEV_COMPOSE) $(ALL_PROFILES) down -v --remove-orphans

dev-urls: ## [DEV] Показать адреса сервисов и LGTM-дашбордов
	@echo ""
	@echo "=== DEV API ==="
	@echo "  Storefront (BFF):          http://localhost:8080"
	@echo "  Identity / Catalog / Order:http://localhost:5001 / :5002 / :5003"
	@echo "  Inventory / Support / Web: http://localhost:5004 / :5005 / :5006"
	@echo "=== DEV Инфра & LGTM ==="
	@echo "  PostgreSQL (7 DBs):        127.0.0.1:5432..5438 (identity,catalog,order,saga,inventory,support,keycloak)"
	@echo "  Keycloak (HTTP / HTTPS):   http://localhost:8180 / https://localhost:8443"
	@echo "  RabbitMQ / Kafka UI / S3:  http://localhost:15672 / :8091 / :9001"
	@echo "  Grafana / Prom / Loki / T: http://localhost:3000 / :9090 / :3100 / :3200"
	@echo ""

# ------------------------------------------------------------------------------
# TEST стенд (docker-compose.test.yml + .env.test, порты 18080 / 15001-15006)
# ------------------------------------------------------------------------------

test-up-apis: env certs ## [TEST] Поднять тестовый стенд (infra + init/migrate с --rm + 6 API + LGTM)
	$(TEST_COMPOSE) up -d --wait
	bash scripts/compose-bootstrap.sh docker-compose.test.yml .env.test all
	$(TEST_COMPOSE) --profile apis --profile obs up -d
	@echo "TEST Storefront: http://localhost:18080 | TEST Grafana: http://localhost:13000"

test-up: env certs ## [TEST] Поднять полный тестовый стенд (infra + init/migrate --rm + API + workers + LGTM)
	$(TEST_COMPOSE) up -d --wait
	bash scripts/compose-bootstrap.sh docker-compose.test.yml .env.test all
	$(TEST_COMPOSE) --profile workers --profile obs up -d
	@echo "TEST Storefront: http://localhost:18080 | TEST Grafana: http://localhost:13000"

test-load: env ## [TEST] Запустить k6 на тестовом стенде (--rm): make test-load K6_DURATION=5m K6_VUS=25
	K6_SCRIPT=$(K6_SCRIPT) K6_VUS=$(K6_VUS) K6_DURATION=$(K6_DURATION) \
		$(TEST_COMPOSE) --profile loadtest run --rm k6

test-ps: ## [TEST] Статус контейнеров тестового стенда
	$(TEST_COMPOSE) $(ALL_PROFILES) ps -a

test-logs: ## [TEST] Логи тестового стенда
	$(TEST_COMPOSE) $(ALL_PROFILES) logs -f --tail=100

test-down: ## [TEST] Остановить и полностью очистить тестовый стенд (-v)
	$(TEST_COMPOSE) $(ALL_PROFILES) down -v --remove-orphans

# ------------------------------------------------------------------------------
# PROD окружение (docker-compose.prod.yml + .env.prod)
# ------------------------------------------------------------------------------

prod-check: ## [PROD] Проверить .env.prod и конфиг docker-compose.prod.yml
	@test -f .env.prod || (echo "Создайте .env.prod из .env.prod.example" && exit 1)
	@$(PROD_COMPOSE) --profile migrate config -q
	@echo "OK: prod compose валиден."

prod-migrate: prod-check ## [PROD] Прогнать все 5 миграторов БД (каждый контейнер удаляется через --rm)
	bash scripts/compose-bootstrap.sh docker-compose.prod.yml .env.prod migrate

prod-up: prod-check ## [PROD] Поднять production-сервисы (immutable images, read-only, limits)
	$(PROD_COMPOSE) up -d --pull always

prod-up-ci: prod-check ## [PROD] Поднять production-сервисы + Jenkins Controller (профиль ci)
	$(PROD_COMPOSE) --profile ci up -d --pull always

prod-ps: ## [PROD] Статус production-контейнеров
	$(PROD_COMPOSE) ps

prod-logs: ## [PROD] Логи production-контейнеров
	$(PROD_COMPOSE) logs -f --tail=100

prod-down: ## [PROD] Остановить production-контейнеры (БД внешние, тома не трогаются)
	$(PROD_COMPOSE) down --remove-orphans

# ------------------------------------------------------------------------------
# Сборка образов, .NET 10 тесты, Helm lint, k6 на DEV и локальный сайт
# ------------------------------------------------------------------------------

build: env ## Собрать все Docker-образы поочерёдно (без OOM BuildKit на 8 ГБ RAM)
	for svc in \
		storefront-api \
		identity-migrator identity-api identity-outbox-worker identity-keycloak-worker \
		catalog-migrator catalog-api catalog-owner-worker catalog-outbox-worker catalog-search-worker catalog-readmodel-worker \
		order-migrator order-api order-outbox-worker order-saga-worker \
		inventory-migrator inventory-api inventory-outbox-worker inventory-saga-worker inventory-readmodel-worker \
		support-migrator support-api support-ticket-worker support-telegram-worker support-web; do \
		echo "=== Building $$svc ==="; \
		DOCKER_BUILDKIT=1 $(DEV_COMPOSE) --profile workers --profile migrate build "$$svc" || exit 1; \
	done

build-svc: env ## Собрать один образ: make build-svc SVC=inventory-migrator
	DOCKER_BUILDKIT=1 $(DEV_COMPOSE) --profile workers --profile migrate build $(SVC)

loadtest: env ## [DEV] Запустить k6 против DEV Storefront (--rm): make loadtest K6_DURATION=5m K6_VUS=25
	docker run --rm --network productsflow-net \
		-v "$(CURDIR)/$(BACKEND_DIR)/loadtests:/loadtests:ro" \
		-e BASE_URL=http://storefront-api:8080 \
		-e K6_PROMETHEUS_RW_SERVER_URL=http://prometheus:9090/api/v1/write \
		grafana/k6:latest run -o experimental-prometheus-rw --vus $(K6_VUS) --duration $(K6_DURATION) /loadtests/k6/$(K6_SCRIPT)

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
