# Jenkins CI для Order — Памятка по пайплайну

Файл [`Jenkinsfile`](Jenkinsfile) реализует Declarative Pipeline для микросервиса `Order`:

1. **`Prepare Version`** — формирует неизменяемый тег `sha-<7 символов commit>` (или использует переданный `IMAGE_TAG`).
2. **`Restore & Build (.NET 10)`** — `dotnet restore ProductsFlow.sln` + строгий `dotnet build -c Release --no-restore -p:GenerateDocumentationFile=true -warnaserror`.
3. **`Unit & Architecture Tests (Coverage)`** — `dotnet test ProductsFlow.sln -c Release --no-build --collect:"XPlat Code Coverage"`, архивирует `.trx` и `coverage.cobertura.xml`.
4. **`Order Integration Tests (Testcontainers)`** — опциональная стадия (`RUN_INTEGRATION_TESTS=true`, требует Docker на агенте) с фильтром `FullyQualifiedName~Order`.
5. **`Helm Lint & Template Check`** — проверяет `helm/order` для `values-dev.yaml` и `values-prod.yaml`.
6. **`Build Docker Images (4 targets)`** — параллельная сборка `api`, `migrator`, `saga-worker` и `outbox-worker` с BuildKit.
7. **`Push Images to Registry`** — публикация 4 образов с единым тегом (`main` или `PUSH_IMAGES=true`).
8. **`Update Helm Values (ArgoCD GitOps)`** — обновление `global.imageTag` в `helm/order/values-<env>.yaml` для ArgoCD.

Обязательные Jenkins Credentials: `productsflow-registry-creds` и `productsflow-gitops-creds`.
