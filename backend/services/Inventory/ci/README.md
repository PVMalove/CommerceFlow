# Jenkins CI для Inventory

Файл [`Jenkinsfile`](Jenkinsfile) реализует Declarative Pipeline для микросервиса `Inventory`:

1. **Restore & Build (.NET 10):** `dotnet build backend/ProductsFlow.sln -c Release -p:GenerateDocumentationFile=true -warnaserror`.
2. **Unit & Architecture Tests:** прогон тестов со сбором `XPlat Code Coverage` (Cobertura).
3. **Inventory Integration Tests:** опциональные Testcontainers-тесты (`FullyQualifiedName~Inventory`).
4. **Helm Lint & Template Check:** валидация `helm/inventory` для `values-dev.yaml` и `values-prod.yaml`.
5. **Build Docker Images (5 targets):** параллельная сборка `api`, `migrator`, `saga-worker`, `outbox-worker`, `readmodel-worker`.
