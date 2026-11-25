# Образовательная база ProductsFlow (`docs/education`)

Этот раздел собран как единый справочник для **подготовки к техническим собеседованиям** и **глубокого разбора реальной архитектуры платформы ProductsFlow (.NET 10 / C# 13)**. Все теоретические концепции подкреплены схемами Mermaid, реальными классами проекта, разбором компромиссов и контрольными вопросами.

## Содержание

| № | Файл | Тема | Что внутри |
| --- | --- | --- | --- |
| 1 | [01-authn-authz-microservices.md](01-authn-authz-microservices.md) | **Аутентификация и авторизация в микросервисах** | AuthN vs AuthZ, OAuth 2.0 / OIDC, JWT/JWKS, почему роли и tenant не берутся из токена, гибрид A+B+C, multi-tenancy, блокировки от гонки деактивации и записи, типовые атаки |
| 2 | [02-keycloak-deep-dive.md](02-keycloak-deep-dive.md) | **Keycloak в платформе ProductsFlow** | Граница ответственности Keycloak vs Identity vs Catalog, разбор `productsflow-realm.json` (10 клиентов), Standard Token Exchange V2, белый список `azp`, двухфазная деактивация и отзыв online/offline-сессий (Keycloak 26.8.2), согласованная реактивация + grace-window, provisioning и reconciliation |
| 3 | [03-architecture-and-patterns.md](03-architecture-and-patterns.md) | **Архитектура и паттерны проекта** | Clean Architecture + DDD, Aggregates/VO/Policies, Result Pattern (CFE), CQRS без MediatR + Scrutor Decorators, Minimal API REPR, Event Sourcing, Polyglot Persistence, Transactional & Leased Outbox, Inbox, MassTransit Saga, OpenTelemetry, SLO и Kubernetes Ops |
| 4 | [04-csharp-dotnet-language-theory.md](04-csharp-dotnet-language-theory.md) | **Конструкции C# и внутренняя кухня .NET 10** | Стек/куча, `readonly record struct`, `sealed`, pattern matching, primary constructors, `async/await` state machine, `IAsyncEnumerable`, `SemaphoreSlim`/`volatile`/`Interlocked`, ковариантность/контравариантность, `static`-лямбды, `Span<T>`, `SocketsHttpHandler`, `TimeProvider`, Source Generators, CLR GC + DATAS |

## Рекомендуемый порядок изучения

```mermaid
flowchart LR
    A["04 · C# и .NET под капотом"] --> B["03 · Архитектура и паттерны"]
    B --> C["01 · AuthN и AuthZ в микросервисах"]
    C --> D["02 · Keycloak Deep Dive"]
```

- Если цель — **быстро подготовиться к собеседованию по .NET/C#**: начните с [04-csharp-dotnet-language-theory.md](04-csharp-dotnet-language-theory.md), затем [03-architecture-and-patterns.md](03-architecture-and-patterns.md).
- Если цель — **системный дизайн безопасности и OIDC/Keycloak**: начните с [01-authn-authz-microservices.md](01-authn-authz-microservices.md) и перейдите к [02-keycloak-deep-dive.md](02-keycloak-deep-dive.md).

## Связанные материалы в репозитории

- Контракт сервиса Identity: `backend/services/Identity/README.md`
- Конфигурация realm Keycloak: `backend/services/Identity/keycloak/README.md` и `backend/services/Identity/keycloak/productsflow-realm.json`
- Контракт сервиса Catalog: `backend/services/Catalog/README.md`
- Общая библиотека проверки JWT: `backend/libs/ProductsFlow.Security.Identity/`
