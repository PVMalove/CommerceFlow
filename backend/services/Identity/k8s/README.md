# Kubernetes-манифесты микросервиса Identity

Каталог содержит прямые манифесты Kubernetes для 4 изолированных хостов `Identity`:

- `job-migrator.yaml` — одноразовый Job (`--migrate`, `DOTNET_gcServer=0`, DDL-секрет PostgreSQL).
- `deployment-api.yaml` — HTTP API (`:8080`, пробы `/health/live` и `/health/ready`, Prometheus `/metrics`, без секретов RabbitMQ и Keycloak Admin).
- `deployment-outbox-worker.yaml` — воркер RabbitMQ Outbox и подтверждений барьера Catalog (только DB + RabbitMQ + `DeactivationProofKey`).
- `deployment-keycloak-worker.yaml` — воркер Keycloak Admin REST (только DB + `Keycloak__RevocationClientSecret`).
- `service-api.yaml`, `ingress.yaml`, `pdb.yaml`, `hpa-api.yaml`, `networkpolicy.yaml`.
