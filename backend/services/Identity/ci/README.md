# CI/CD (Jenkinsfile) микросервиса Identity

`ci/Jenkinsfile` выполняет:
1. `dotnet restore` и `dotnet build -c Release -p:GenerateDocumentationFile=true -warnaserror`.
2. Запуск 3 тестовых сборок Identity (`Domain.Tests`, `Application.Tests`, `Infrastructure.Tests`) со сбором покрытия Cobertura.
3. Опциональный запуск интеграционных тестов Testcontainers (`RUN_INTEGRATION_TESTS=true`).
4. `helm lint` и `helm template` для `dev` и `prod`.
5. Параллельную сборку 4 Docker-образов (`api`, `migrator`, `outbox-worker`, `keycloak-worker`), публикацию в registry и GitOps-обновление тега для ArgoCD.
