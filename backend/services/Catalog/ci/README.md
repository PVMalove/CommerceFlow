# Jenkins CI для Catalog — Памятка по пайплайну и подсказки

Файл [`Jenkinsfile`](Jenkinsfile) реализует **Declarative Pipeline** для сборки, тестирования, упаковки 5 Docker-образов и обновления GitOps-манифестов для ArgoCD.

---

## 1. Из каких этапов (Stages) состоит пайплайн

1. **`Prepare Version`** — вычисляет неизменяемый тег образа `sha-<7 символов git commit>` (если `IMAGE_TAG` не задан вручную). Использование `latest` в продакшене ломает воспроизводимость и откаты!
2. **`Restore & Build (.NET 10)`** — `dotnet restore` + строгий `dotnet build -c Release --no-restore -p:GenerateDocumentationFile=true -warnaserror`. Любая отсутствующая XML-документация (`CS1591`) или уязвимость NuGet останавливают сборку до тестов и Docker.
3. **`Unit Tests`** — `dotnet test --no-build` (не пересобирает повторно), сохраняет `.trx`-отчёт в артефакты сборки через `post { always }`.
4. **`Helm Lint & Template Check`** — проверяет чарт `helm/catalog` на `values-dev.yaml` и `values-prod.yaml` до публикации образов.
5. **`Build Docker Images (5 targets)`** — запускает **параллельно** (`parallel { ... }`) сборку всех 5 target'ов из `services/Catalog/Dockerfile` (`api`, `migrator`, `owner-worker`, `outbox-worker`, `search-worker`) с `DOCKER_BUILDKIT=1` (кэш слоёв `restore` используется повторно).
6. **`Push Images to Registry`** — выполняется только на ветке `main` или при явном флаге `PUSH_IMAGES=true`. Логин делается через `withCredentials` и `--password-stdin` (пароль не попадает в `ps` и логи Jenkins).
7. **`Update Helm Values (ArgoCD GitOps)`** — обновляет `global.imageTag` в `helm/catalog/values-<env>.yaml` (разделение CI и CD: Jenkins отвечает за сборку/артефакты и обновление Git, а фактический деплой в Kubernetes выполняет **ArgoCD**!).

---

## 2. Подсказки по настройке Jenkins

- **Требования к Jenkins-агенту:** установленные `.NET 10 SDK` (версия из `backend/global.json`), `docker` с BuildKit, `git` и (желательно) `helm`. В кластере Kubernetes агенты удобно запускать динамически через Kubernetes Plugin с pod-шаблоном (контейнеры `dotnet-sdk` + `kaniko`/`buildkit` + `helm`).
- **Обязательные Credentials (Manage Jenkins → Credentials):**
  - `productsflow-registry-creds` (`Username with password`) — доступ на push в `REGISTRY` (`ghcr.io` / Harbor / корпоративный registry).
  - `productsflow-gitops-creds` (`Username with password`) — токен с правом коммита в ветку/репозиторий GitOps.
- **`disableConcurrentBuilds()` и `timeout(25m)`:** защищают агент от гонок за workspace/кэш и от зависших сборок.
- **`post { always { docker logout ...; cleanWs() } }`:** гарантирует удаление временных секретов Docker-сессии и очистку диска агента даже при падении пайплайна.
- **Multibranch Pipeline:** в Jenkins создай *Multibranch Pipeline* и укажи Script Path = `backend/services/Catalog/ci/Jenkinsfile` — тогда на PR будут прогоняться Build + Tests + Helm Lint + локальный Docker Build без push, а на `main` автоматически пойдёт публикация образов.
