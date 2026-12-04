# План практики и бэклог по сервисам ProductsFlow

Общий план практических заданий и бэклог развития сервисов проекта с опорой на базу знаний [`site/knowledge-base`](../../site/knowledge-base).

## Текущий трек: сервис `Payment`

Подробнее и список заданий — в [`docs/practice/payment/README.md`](./payment/README.md).

- [ ] **01. Domain-слой `Payment`:** сверка `AuthorizationUnknown` и идемпотентные доменные события (`IDomainEvent`) — [01-domain-reconciliation-and-domain-events.md](./payment/01-domain-reconciliation-and-domain-events.md) *(в работе)*

## Бэклог

### 1. Сервис уведомлений (`Notifications` / `NotificationService`)
Реализовать отдельный downstream-сервис уведомлений (Email / SMS / Push / SignalR), полностью отвязанный от критического пути `Checkout` и `Payment`, как описано в [`saga-checkout-optimistic-concurrency.md`](../../site/knowledge-base/saga-checkout-optimistic-concurrency.md#51-сбой-сервиса-уведомлений-фиксировать-сделку-или-откатывать):

- [ ] **Контракты и подписка (Forward Recovery):** потребление доменных событий (`DealConfirmed`, `DealStatusChanged`, `PaymentCaptured`, `PaymentVoided` и др.) из отдельной очереди / независимой Consumer Group без влияния на фиксацию сделки и `Checkout`.
- [ ] **Дедупликация и Transactional Inbox:** защита от повторной отправки уведомлений при at-least-once доставке по составному уникальному ключу `(EntityId, EventType, Channel, Recipient)` (или `MessageId` + ключ доставки).
- [ ] **Политики отказоустойчивости:** `Retry` с exponential backoff + jitter, `Circuit Breaker` на внешних шлюзах (SMTP/SMS/Push) и **fallback-канал** (например, Push → Email/SMS) при деградации основного провайдера.
- [ ] **Dead Letter Queue (DLQ) и Replay:** изоляция неисправимых сообщений в `_error` / DLT, метрики/алерты и ручной/автоматический replay уведомлений без перезапуска `Checkout` и саги.
- [ ] **Наблюдаемость и тестирование:** проброс `trace_context` / `CorrelationId`, структурированное логирование без утечки PII, unit- и интеграционные тесты на ретраи, дубликаты и падение провайдера.
