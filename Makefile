# ==============================================================================
# ProductsFlow — Единый Makefile для локальной разработки, Docker Compose,
# .NET 10 сборки/тестов, Helm lint, нагрузочных тестов k6 и сайта документации.
# ==============================================================================

SHELL := /usr/bin/env bash
.DEFAULT_GOAL := help

COMPOSE        := docker compose
ALL_PROFILES   := --profile apis --profile workers --profile obs --profile voice
BACKEND_DIR    := backend
SLN            := $(BACKEND_DIR)/ProductsFlow.sln
SVC            ?= storefront-api
SITE_PORT      ?= 8888
K6_PROFILE     ?= smoke
K6_BASE_URL    ?= http://localhost:8080

ifneq (,$(wildcard .env))
  include .env
  export
endif

.PHONY: help env check-env urls \
        up-infra up-obs up-apis up up-all up-voice \
        build build-no-cache migrate \
        ps logs logs-svc restart down clean \
        dotnet-build test test-integration lint-helm loadtest \
        site-serve

# ------------------------------------------------------------------------------
# Справка и окружение
# ------------------------------------------------------------------------------

help: ## Показать список всех команд
	@echo ""
	@echo "ProductsFlow — доступные команды Make:"
	@echo ""
	@grep -E '^[a-zA-Z0-9_-]+:.*?## .*$$' $(MAKEFILE_LIST) | \
		awk 'BEGIN {FS = ":.*?## "}; {printf "  \033[36m%-20s\033[0m %s\n", $$1, $$2}'
	@echo ""

env: ## Создать .env из .env.example (если ещё не существует)
	@if [ ! -f .env ]; then \
		cp .env.example .env; \
		echo "Создан файл .env из .env.example — при необходимости обновите секреты."; \
	else \
		echo "Файл .env уже существует (пропущено)."; \
	fi

check-env: ## Проверить наличие .env и валидность всех docker-compose файлов
	@test -f .env || (echo "Ошибка: .env не найден. Выполните 'make env'." && exit 1)
	@$(COMPOSE) $(ALL_PROFILES) config -q
	@echo "OK: .env и все Docker Compose файлы валидны."

urls: ## Вывести локальные адреса сервисов и UI-инструментов
	@echo ""
	@echo "=== API микросервисов ==="
	@echo "  Storefront (BFF):   http://localhost:$${STOREFRONT_HTTP_PORT:-8080}"
	@echo "  Identity API:       http://localhost:$${IDENTITY_HTTP_PORT:-5001}"
	@echo "  Catalog API:        http://localhost:$${CATALOG_HTTP_PORT:-5002}"
	@echo "  Order API:          http://localhost:$${ORDER_HTTP_PORT:-5003}"
	@echo "  Inventory API:      http://localhost:$${INVENTORY_HTTP_PORT:-5004}"
	@echo "  Support API:        http://localhost:$${SUPPORT_HTTP_PORT:-5005}"
	@echo "  Support Web UI:     http://localhost:$${SUPPORT_WEB_PORT:-5006}"
	@echo ""
	@echo "=== Инфраструктура и Админки ==="
	@echo "  Keycloak Admin:     http://localhost:$${KEYCLOAK_PORT:-8180}"
	@echo "  RabbitMQ UI:        http://localhost:$${RABBITMQ_MGMT_PORT:-15672}"
	@echo "  Kafka UI:           http://localhost:$${KAFKA_UI_PORT:-8091}"
	@echo "  OpenSearch:         http://localhost:$${OPENSEARCH_PORT:-9200}"
	@echo "  MinIO Console:      http://localhost:$${MINIO_CONSOLE_PORT:-9001}"
	@echo ""
	@echo "=== Observability (LGTM Stack) ==="
	@echo "  Grafana (SLO/Logs/Traces): http://localhost:$${GRAFANA_PORT:-3000}"
	@echo "  Prometheus:                http://localhost:$${PROMETHEUS_PORT:-9090}"
	@echo "  Loki API:                  http://localhost:$${LOKI_PORT:-3100}"
	@echo "  Tempo API:                 http://localhost:$${TEMPO_PORT:-3200}"
	@echo ""

# ------------------------------------------------------------------------------
# Docker Compose: запуск, сборка, миграции, остановка
# ------------------------------------------------------------------------------

up-infra: env ## Запустить только инфраструктуру (PG, MSSQL, Mongo, Redis, RabbitMQ, Kafka, OpenSearch, MinIO, Keycloak)
	$(COMPOSE) up -d
	@$(MAKE) urls

up-obs: env ## Запустить LGTM-стек Observability (OTel Collector, Prometheus, Loki, Tempo, Grafana)
	$(COMPOSE) --profile obs up -d

up-apis: env ## Запустить инфраструктуру + миграторы + 6 API (Storefront, Identity, Catalog, Order, Inventory, Support)
	$(COMPOSE) --profile apis up -d --build
	@$(MAKE) urls

up: up-all ## Алиас для полной платформы (infra + migrators + APIs + workers + observability)

up-all: env ## Запустить всю платформу целиком (infra + 6 API + все Bulkhead-воркеры + Observability)
	$(COMPOSE) --profile workers --profile obs up -d --build
	@$(MAKE) urls

up-voice: env ## Дополнительно поднять Support Whisper и VoiceWorker
	$(COMPOSE) --profile voice up -d --build

build: env ## Собрать Docker-образы всех 6 микросервисов и воркеров (BuildKit)
	DOCKER_BUILDKIT=1 $(COMPOSE) --profile workers build

build-no-cache: env ## Пересобрать все Docker-образы без кэша
	DOCKER_BUILDKIT=1 $(COMPOSE) --profile workers build --no-cache

migrate: env ## Прогнать все 5 миграторов БД (Identity, Catalog, Order, Inventory, Support)
	$(COMPOSE) --profile apis up --no-deps \
		identity-migrator catalog-migrator order-migrator inventory-migrator support-migrator

ps: ## Показать статус всех контейнеров проекта
	$(COMPOSE) $(ALL_PROFILES) ps

logs: ## Смотреть логи всех запущенных контейнеров (follow)
	$(COMPOSE) $(ALL_PROFILES) logs -f --tail=100

logs-svc: ## Смотреть логи одного сервиса: make logs-svc SVC=order-api
	$(COMPOSE) $(ALL_PROFILES) logs -f --tail=200 $(SVC)

restart: ## Перезапустить один сервис: make restart SVC=storefront-api
	$(COMPOSE) $(ALL_PROFILES) restart $(SVC)

down: ## Остановить и удалить контейнеры (тома данных сохраняются)
	$(COMPOSE) $(ALL_PROFILES) down --remove-orphans

clean: ## Полная очистка: остановить контейнеры и УДАЛИТЬ все тома БД (volumes)
	$(COMPOSE) $(ALL_PROFILES) down -v --remove-orphans

# ------------------------------------------------------------------------------
# .NET 10: сборка, тесты, Helm lint и нагрузочные тесты k6
# ------------------------------------------------------------------------------

dotnet-build: ## Собрать ProductsFlow.sln в Release с 0 предупреждений (-warnaserror)
	dotnet build $(SLN) -c Release -p:GenerateDocumentationFile=true -warnaserror

test: ## Запустить быстрые модульные, контрактные и архитектурные тесты (без Docker)
	dotnet test $(SLN) -c Release --filter "FullyQualifiedName!~IntegrationTests"

test-integration: ## Запустить интеграционные тесты Testcontainers (требует запущенный Docker)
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

loadtest: ## Запустить k6 SLO-тест против Storefront: make loadtest K6_PROFILE=load
	k6 run -e BASE_URL=$(K6_BASE_URL) -e PROFILE=$(K6_PROFILE) $(BACKEND_DIR)/loadtests/k6/storefront.js

# ------------------------------------------------------------------------------
# Сайт документации и подготовки к собеседованиям (site/)
# ------------------------------------------------------------------------------

site-serve: ## Запустить локальный предпросмотр сайта (41 глава) на http://localhost:8888
	@echo "Открывайте http://localhost:$(SITE_PORT) (Ctrl+C для остановки)"
	python3 -m http.server $(SITE_PORT) --directory site
