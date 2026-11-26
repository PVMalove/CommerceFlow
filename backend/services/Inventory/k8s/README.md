# Kubernetes-манифесты Inventory (5 хостов)

Базовые манифесты для полиглотной CQRS-архитектуры `Inventory` (PostgreSQL Write DB + MongoDB Read-Model DB + Apache Kafka + MassTransit/RabbitMQ):

- `deployment-api.yaml` — HTTP API (`:8080`, `DOTNET_gcServer=1`, `DATAS=1`, `0x4B`, `/health/live`, `/health/ready`, `/metrics`).
- `job-migrator.yaml` — PreSync Job миграций PostgreSQL (`001_initial.sql` + `inventory_inbox`) и инициализации MongoDB (`DOTNET_gcServer=0`).
- `deployment-saga-worker.yaml` — воркер саги MassTransit + TTL-освобождение просроченных резервов.
- `deployment-outbox-worker.yaml` — изолированный воркер PostgreSQL Outbox → Apache Kafka.
- `deployment-readmodel-worker.yaml` — изолированный воркер Apache Kafka → MongoDB Read-Model.
- `service-and-ingress.yaml`, `pdb-and-hpa.yaml` — `ClusterIP`, внешний `Ingress` (`/api/v1/inventory`), PDB и HPA.
