# ProductsFlow.Order.Contracts — Wire-контракты распределённой саги заказов

Чистая библиотека внешних интеграционных контрактов распределённой саги оформления заказа (`Order` ↔ `Inventory` ↔ `Payment`). Не содержит доменной логики, EF Core, ASP.NET Core и брокерных зависимостей — используется как безопасный общий wire-контракт без перекрёстных ссылок между микросервисами.

---

## Состав контрактов (`Sagas/`)

| Категория | Типы | Направление |
| --- | --- | --- |
| **Запуск и отмена саги** | `StartOrderSaga`, `CancelOrderSaga`, `OrderSagaLine`, `OrderSagaTimeout`, `OrderSagaFinished` | `Order.Host.Api` / `Order.Sagas` |
| **Команды и ответы `Inventory`** | `OrderInventoryCommand`, `OrderInventoryReserved`, `OrderInventoryAllocated`, `OrderInventoryReleased` | `Order` ↔ `Inventory.Sagas` |
| **Команды и ответы `Payment`** | `OrderSagaCommand`, `OrderSagaCommandKind`, `OrderPaymentAuthorized`, `OrderPaymentCaptured`, `OrderPaymentVoided`, `OrderCaptureReconciled`, `CaptureReconciliationOutcome` | `Order` ↔ `Payment` |

---

## Граница ответственности

- Изменения контрактов должны сохранять обратную совместимость wire-схемы сообщений между оркестратором (`Order.Host.SagaWorker`) и участниками (`Inventory.Host.SagaWorker`, `Payment`).
- Подключена строгая проверка XML-документации (`GenerateDocumentationFile = true`, `CS1591` = ошибка сборки).
