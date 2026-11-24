# Jenkins CI для Catalog — Памятка по пайплайну и подсказки

Файл [`Jenkinsfile`](Jenkinsfile) реализует **Declarative Pipeline** для сборки, архитектурного и модульного тестирования с отчётом покрытия (`coverlet.collector`), опционального прогона Polyglot Testcontainers, проверки Helm-чарта, параллельной сборки **6 Docker-образов** и обновления GitOps-манифестов для ArgoCD.

---

## 1. Этапы (Stages) пайплайна

| # | Stage | Что делает | Условие запуска |
| --- | --- | --- | --- |
| 1 | **`Prepare Version`** | Вычисляет неизменяемый тег `sha-<7 символов git commit>` (если `IMAGE_TAG` не передан вручную). Использование `latest` в продакшене ломает воспроизводимость и откаты. | Всегда |
| 2 | **`Restore & Build (.NET 10)`** | `dotnet restore ProductsFlow.sln` + строгий `dotnet build -c Release --no-restore -p:GenerateDocumentationFile=true -warnaserror`. Любой пропуск XML-документации (`CS1591`), ошибка контракта или CVE останавливают сборку до тестов и Docker. | Всегда |
| 3 | **`Unit & Architecture Tests (Coverage)`** | `dotnet test ProductsFlow.sln -c Release --no-build --collect:"XPlat Code Coverage"` — прогоняет все модульные и архитектурные тесты (`CatalogArchitectureTests`) без пересборки и архивирует `.trx` + `coverage.cobertura.xml`. | Всегда |
| 4 | **`Integration Tests (Polyglot Testcontainers)`** | Запускает реальные контейнерные тесты MS SQL Server + PostgreSQL Read-Model (`ProductsFlow.Infrastructure.IntegrationTests`) со сборкой `-warnaserror` и фильтром `Catalog\|ProductEventSourcingIntegrationTests`, архивирует `.trx`. | `RUN_INTEGRATION_TESTS == true` |
| 5 | **`Helm Lint & Template Check`** | Выполняет `helm lint` и `helm template` чарта `helm/catalog` на обеих конфигурациях (`values-dev.yaml` и `values-prod.yaml`) до сборки образов. | Всегда (при наличии `helm` на агенте) |
| 6 | **`Build Docker Images (6 targets)`** | Параллельно (`parallel { ... }`) собирает 6 образов из `services/Catalog/Dockerfile` (`api`, `migrator`, `owner-worker`, `outbox-worker`, `search-worker`, `readmodel-worker`) с `DOCKER_BUILDKIT=1` (общий кэш слоя `dotnet restore`). | Всегда |
| 7 | **`Push Images to Registry`** | Логинится через `withCredentials` + `--password-stdin` (секрет не попадает в `ps` и логи) и публикует все 6 образов с общим тегом `${RESOLVED_IMAGE_TAG}`. | Ветка `main` или `PUSH_IMAGES == true` |
| 8 | **`Update Helm Values (ArgoCD GitOps)`** | Обновляет `global.imageTag` в `helm/catalog/values-<env>.yaml` — разделение ответственности CI (Jenkins собирает и фиксирует тег в Git) и CD (ArgoCD выполняет `PreSync` миграцию и rolling update в кластере). | `GITOPS_ENV != 'none'` и (`main` или `PUSH_IMAGES == true`) |

---

## 2. Параметры сборки

| Параметр | По умолчанию | Назначение |
| --- | --- | --- |
| `IMAGE_TAG` | `""` (`sha-<short_commit>`) | Ручное переопределение тега (например, `v1.4.0` для релиза) |
| `RUN_INTEGRATION_TESTS` | `false` | Включает стадию Polyglot Testcontainers (требует Docker daemon на Jenkins-агенте) |
| `PUSH_IMAGES` | `false` | Принудительная публикация образов из feature/release веток |
| `GITOPS_ENV` | `none` (`none` / `dev` / `prod`) | Какой `values-<env>.yaml` обновить для ArgoCD |

---

## 3. Подсказки по настройке Jenkins

- **Требования к Jenkins-агенту:** `.NET 10 SDK` (версия из `backend/global.json`), `docker` с BuildKit, `git` и `helm`. В Kubernetes удобно использовать динамические агенты через Kubernetes Plugin (pod-шаблон с контейнерами `dotnet-sdk` + `buildkit`/`dind` + `helm`).
- **Обязательные Credentials (`Manage Jenkins → Credentials`):**
  - `productsflow-registry-creds` (`Username with password`) — доступ на push в `REGISTRY` (`ghcr.io` / Harbor / корпоративный registry).
  - `productsflow-gitops-creds` (`Username with password`) — токен с правом коммита в GitOps-репозиторий.
- **Просмотр покрытия кода:** установите в Jenkins плагин **Coverage Plugin** (`recordCoverage(tools: [[parser: 'COBERTURA', pattern: 'backend/TestResults/unit/**/coverage.cobertura.xml']])`) поверх архивируемых Cobertura XML-отчётов.
- **Гигиена и защита агента:** `disableConcurrentBuilds()` защищает кэш/workspace от гонок, `timeout(25m)` прерывает зависшие сборки, а `post { always { docker logout ...; cleanWs() } }` удаляет сессию registry и временные файлы даже при падении пайплайна.
- **Multibranch Pipeline:** укажите Script Path = `backend/services/Catalog/ci/Jenkinsfile` — на PR будут выполняться Build + Unit/Architecture Tests + Coverage + Helm Lint + Docker Build без push, а на `main` — публикация 6 образов и обновление GitOps.
