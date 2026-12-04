# Задание 01. Domain-слой `Payment`: сверка `AuthorizationUnknown` и идемпотентные доменные события (`IDomainEvent`)

> **Сервис:** `backend/services/Payment` (`ProductsFlow.Payment.Domain`)  
> **Баланс фокуса:** 60% механика распределённых систем / 40% современный C# и .NET

---

## Тема из `site` и фокус C#

**Распределённые системы (60%):**
- **Неопределённый исход внешней операции (Ambiguous Timeout / Unknown Outcome) и граница Pivot в саге:** [saga-checkout-optimistic-concurrency.md](../../../site/knowledge-base/saga-checkout-optimistic-concurrency.md) (раздел *«1. Saga и Pivot»* — обработка состояния «Исход неизвестен», сверка по стабильному идентификатору до решения о компенсации или продолжении).
- **Идемпотентная генерация фактов для Transactional Outbox:** [outbox-inbox-idempotency-brokers.md](../../../site/knowledge-base/outbox-inbox-idempotency-brokers.md) (разделы *«3. Leased Outbox»* и *«4. Transactional Inbox и Idempotency-Key»* — почему Outbox питается доменными фактами, а повторная доставка команды не должна порождать дубликат события).

**Современный C# / .NET (40%):**
- Иерархия неизменяемых доменных событий на базе `abstract record` + `sealed record` с реализацией [`IDomainEvent`](../../../backend/libs/ProductsFlow.Kernel.Domain/Abstractions/IDomainEvent.cs) и защитой секретов от утечки в `ToPayload()` / `ToString()`.
- Исчерпывающий **кортежный pattern matching** (`(Status, outcome) switch { ... }`) для описания таблицы переходов конечного автомата агрегата.
- Явная передача детерминированного UTC-времени (`DateTimeOffset occurredAtUtc`) во все мутирующие методы агрегата (подготовка домена к работе с `TimeProvider` на Application-слое без скрытого `DateTimeOffset.UtcNow`).
- Nullable Reference Types и работа с `Result<T, DomainError>` / `UnitResult<DomainError>` без исключений в бизнес-сценариях.
>#### 1. Иерархия событий и защита секретов
>`abstract record` + `sealed record` дают неизменяемость, предсказуемый состав событий и единый контракт `IDomainEvent`. Чтобы секреты не утекли в логи или Outbox, скрывайте чувствительные поля в `PrintMembers`/`ToString()` (например, маской `***`) и явно собирайте безопасный набор полей в `ToPayload()`.
>#### 2. Кортежный `switch` для конечного автомата
>Сопоставление пары `(Status, outcome)` через кортежный `switch` собирает все переходы агрегата в одном месте, помогает проверять границу Pivot и с помощью компилятора отслеживать непокрытые комбинации состояний и исходов.
>#### 3. NRT и `Result` / `UnitResult` без исключений
>Nullable Reference Types явно отделяют обязательные значения от `null` на этапе компиляции. `Result<T, DomainError>` и `UnitResult<DomainError>` возвращают предсказуемые бизнес-ошибки как значения вместо исключений, оставляя исключения для реальных сбоев инфраструктуры и багов.

### Шаг 1. Привязка к теории и чтение текущего кода (15–20 мин)
Не начинай сразу писать код.
- Открой указанные разделы в `site` ([saga-checkout-optimistic-concurrency.md](../../../site/knowledge-base/saga-checkout-optimistic-concurrency.md) и [outbox-inbox-idempotency-brokers.md](../../../site/knowledge-base/outbox-inbox-idempotency-brokers.md)) и прочитай ровно те блоки, на которые опирается задача.
- Посмотри текущий код [`PaymentAuthorization.cs`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/Aggregates/PaymentAuthorization.cs), [`IDomainEvent.cs`](../../../backend/libs/ProductsFlow.Kernel.Domain/Abstractions/IDomainEvent.cs) и существующие тесты ([`PaymentAuthorizationCreationTests.cs`](../../../backend/tests/ProductsFlow.Domains.Tests/PaymentAuthorizationCreationTests.cs), [`PaymentCaptureReconciliationTests.cs`](../../../backend/tests/ProductsFlow.Domains.Tests/PaymentCaptureReconciliationTests.cs)).
- Зафиксируй для себя, как в проекте уже оформлены `Result`/`UnitResult`, ошибки и проверки ключей, чтобы новые изменения выглядели нативно.

---

## Бизнес-история и продакшен-опыт

### Бизнес-риск и цена ошибки
В платежах **таймаут HTTP-запроса к PSP никогда не означает «деньги не списались / не захолдировались»**. Пакет мог дойти до эквайера, банк клиента заморозил сумму на карте, а ответ оборвался по пути назад.

>#### В карточных и эквайринговых сценариях оплата часто делится на три шага:
>- **Authorize** (авторизация / холд) — банк проверяет карту и замораживает («холдит») нужную сумму на счёте клиента. Деньги ещё не списаны окончательно, но для клиента они уже недоступны.
>- **Capture** (подтверждение списания) — команда банку реально списать ранее захолдированные деньги (например, когда заказ подтверждён, договор прошёл проверку или техника готова к выдаче).
>- **Void** (отмена авторизации) — команда снять холд и разморозить деньги на карте клиента, если заказ отменили или сделка сорвалась до списания.
>#### Ключевые статусы и неопределённые состояния:
>- **Declined** (отклонён) — финальный бизнес-отказ банка или шлюза (недостаточно средств, лимит, антифрод, ошибка карты/3DS). Деньги не захолдированы и не списаны; повторять тот же запрос бессмысленно, сага может запускать компенсации до Pivot.
>- **AuthorizationUnknown** — состояние после таймаута или сбоя сети на этапе `Authorize`, когда неизвестно, поставил банк холд или нет. Требует сверки по стабильному ключу операции перед решением о переходе к `Capture`, `Void` или новой попытке (без слепого дубля холда).
>- **CaptureUnknown** — состояние после таймаута или сбоя сети на этапе `Capture`, когда неизвестно, произошло ли фактическое списание денег. Требует сверки по стабильному ключу операции, так как от этого зависит прохождение границы Pivot (если списание является необратимым фактом, сделку уже нельзя откатывать как незавершённую).

В текущем [`PaymentAuthorization.cs`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/Aggregates/PaymentAuthorization.cs) уже закрыта сверка для списания (`CaptureUnknown → ReconcileCapture`), но остались **две критичные продакшен-дыры**:
1. **Тупик `AuthorizationUnknown`:** если при `Authorize` случился `Timeout`, агрегат попадает в `AuthorizationUnknown`, из которого сейчас **нет выхода** — ни сверки, ни последующего `Capture`, ни `Void`. В продакшене это превращается в **зависшие заказы и «призрачные» холды** на картах клиентов на 7–30 дней, шквал обращений в поддержку, ручные разборы в ЛК эквайера и прямую потерю конверсии. А если сервис вместо сверки «оптимистично» создаст новую попытку оплаты с новым ключом — клиент получит **двойную блокировку средств** и высокий риск чарджбэка.
2. **Немой агрегат и риск фантомных событий в Outbox:** XML-комментарии в [`PaymentAuthorization.cs`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/Aggregates/PaymentAuthorization.cs) уже описывают семантику событий для `Reconstitute` и `Snapshot`, а в [`001_initial.sql`](../../../backend/services/Payment/src/Infrastructure/ProductsFlow.Payment.Persistence.Postgres/Migrations/001_initial.sql) уже есть таблица `outbox_messages`, но сам агрегат фактов не порождает. В реальной системе, если события начинают собирать «наспех» в Application-слое, возникает классический баг: при сетевом ретрае команды `Capture(sameKey)` или повторной сверке агрегат возвращает `Success` (идемпотентность сработала!), а хендлер по ошибке **ещё раз кладёт `PaymentCaptured` в Outbox**. Дальше по цепочке сага, фискализация (чеки) и нотификации ловят дубликат, а если в payload события случайно утёк `PaymentMethodToken` — это уже инцидент безопасности (утечка чувствительных данных в Kafka/логи/аналитику).

### Инженерный компромисс (Trade-offs)
- **Что мы получаем:** чистый, детерминированный доменный автомат без сетевых вызовов внутри транзакции БД. Каждое фактическое изменение состояния агрегата атомарно порождает ровно одно доменное событие, готовое к записи в `outbox_messages` в той же локальной транзакции.
- **Чем мы платим:**
  - *Eventual consistency для клиента:* вместо мгновенного «Ок / Ошибка» появляются промежуточные состояния (`AuthorizationUnknown`, `CaptureUnknown`), которые нужно уметь показывать в UI и догонять фоновым reconciliation-воркером.
  - *Усложнение контракта агрегата:* все мутации должны принимать явное время `occurredAtUtc`, а инфраструктура обязана сохранять и очищать накопленные события ровно один раз при коммите.
  - *Рост числа состояний и ветвлений:* матрица переходов требует строгого тестового покрытия, иначе легко оставить нелегальный переход (например, повторное событие после финализации).
- **Когда этот паттерн избыточен / вреден:** для операций без финансовых или необратимых внешних последствий (например, отправка маркетингового письма, инкремент просмотров карточки, прогрев кэша) вводить состояния `*Unknown` + сверку + Outbox-события — это лишняя сложность, раздувающая схему БД и кодовую базу.

### Как об этом рассуждать и рассказывать на практике (структурный разбор)
Опирайся на этот каркас на архитектурных ревью и систем-дизайн / behavioral-интервью:
1. **Контекст и бизнес-риск:** *«В сервисе платежей мы интегрируемся с внешним PSP в рамках checkout-саги. При сетевом таймауте результат операции на стороне эквайера нам неизвестен: наивный ретрай с новым ключом даёт двойной холд/списание, а мгновенный отказ оставляет на карте клиента зависший холд и сломанный заказ».*
2. **Принятое архитектурное решение и инструменты:** *«Мы вынесли неопределённость в явные доменные состояния (`AuthorizationUnknown`, `CaptureUnknown`) внутри агрегата `PaymentAuthorization` и разделили выполнение операции и её сверку (`Lookup* → Reconcile*`). Агрегат сам инкапсулирует таблицу переходов и накапливает типизированные `IDomainEvent` только при фактической смене состояния — чтобы в той же транзакции БД писать их в Outbox».*
3. **Краевые случаи и подводные камни в проде:** *«Самые коварные баги здесь — идемпотентные повторы, которые не должны плодить повторные Outbox-события; повторные `Unknown`-ответы при деградации PSP; восстановление агрегата из БД (`Reconstitute`), которое не должно заново эмитить событие создания; и запрет на попадание `PaymentMethodToken` в JSON-payload событий и логи».*
4. **Измеримый эффект и выводы:** *«Исключили класс инцидентов с двойными списаниями и зависшими холдами без ручных SQL-правок, отвязали время жизни транзакции БД от латентности PSP, а за счёт чистой доменной модели покрыли всю матрицу сбоев быстрыми unit-тестами за миллисекунды».*

### Шаг 2. Осмысление бизнес-риска и закрепление нарратива (5 мин до кода + 5 мин после ревью)
Не пролистывай этот блок как «просто теорию» — он задаёт смысл каждого инварианта в коде:
- **До начала кода:** проговори своими словами, **что именно сломается в проде прямо сейчас**, если выкатить сервис без этих изменений, и какую цену за это заплатит бизнес (зависшие холды, дубликаты в Outbox, утечка токена).
- **После того как код принят на ревью:** сформулируй своими словами в 4–5 предложениях мини-питч по каркасу (*Контекст и риск → Решение → Подводный камень → Эффект*) — как будто отвечаешь на интервью: *«Расскажи про сложную задачу с идемпотентностью и сбоями внешних провайдеров»*. Пришли мне этот мини-питч — я дам короткую обратную связь по формулировкам.

>##### *Задача: «Расскажи про сложную задачу с идемпотентностью и сбоями внешних провайдеров»*

---

## Сценарий в сервисе `payment`

Сейчас в домене [`ProductsFlow.Payment.Domain`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain) есть:
- Агрегат [`PaymentAuthorization`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/Aggregates/PaymentAuthorization.cs) со статусами [`PaymentAuthorizationStatus`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/ValueObjects/PaymentAuthorizationStatus.cs): `Authorized`, `Declined`, `AuthorizationUnknown`, `Voided`, `Captured`, `CaptureUnknown`.
- Снимок [`PaymentState`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/Snapshots/PaymentState.cs), ошибки [`PaymentErrors`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/Errors/PaymentErrors.cs), контракт [`IPspClient`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/Abstractions/IPspClient.cs) и общий контракт [`IDomainEvent`](../../../backend/libs/ProductsFlow.Kernel.Domain/Abstractions/IDomainEvent.cs).

**Что происходит в реальном сценарии:**
1. Оркестратор заказов отправляет команду авторизации с ключом `auth-key-1`. PSP отвечает таймаутом (`PspAuthorizeOutcome.Timeout`).
2. `PaymentAuthorization.Create(...)` фиксирует агрегат в статусе `AuthorizationUnknown`. Пока результат не выяснен, заказ не имеет права считать оплату ни успешной, ни окончательно отклонённой — и нельзя ни списывать (`Capture`), ни отменять (`Void`).
3. Спустя 10 секунд воркер сверки опрашивает PSP по исходному `IdempotencyKey` (`auth-key-1`). PSP может вернуть:
   - подтверждение, что холд реально прошёл → агрегат переходит в `Authorized` и порождает событие, позволяющее саге продолжить оформление (или, если заказ уже успел протухнуть, запустить `Void`!);
   - подтверждение, что авторизация отклонена или не найдена у PSP → агрегат переходит в `Declined` и порождает событие отказа;
   - снова неопределённый ответ (`Unknown`) → статус остаётся `AuthorizationUnknown`, **никакого нового события не эмитится**.
4. В параллель из-за сетевых ретраев брокера/клиента в сервис повторно прилетают `Void(sameKey)`, `Capture(sameKey, ...)`, `ReconcileAuthorization(sameKey, ...)` или `ReconcileCapture(sameKey, ...)` — уже после того, как переход свершился.

### Шаг 3. Дизайн до кода — таблица переходов и компромиссы (15–20 мин)
Возьми блокнот или markdown-заметку и **до единой строчки кода** зафиксируй:
- Полную таблицу переходов: `(Текущий статус, Действие / Outcome, Ключ) → (Новый статус | Ошибка, Какое событие эмитится | 0 событий)`.
- Предварительные ответы на блок **«Вопросы на подумать»** ниже (clock skew, семантика ошибок для `AuthorizationUnknown`, защита коллекции `DomainEvents` от мутации снаружи).
- Если сомневаешься между двумя вариантами — можешь прямо на этом шаге прийти ко мне и обсудить их как на design review, до написания кода.

---

## Что нужно реализовать (задача)

Работай в [`ProductsFlow.Payment.Domain`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain) (и при необходимости аккуратно обнови существующие тесты и [`MockPspAdapter.cs`](../../../backend/services/Payment/src/Infrastructure/ProductsFlow.Payment.Psp/Psp/MockPspAdapter.cs), если расширишь `IPspClient`).

1. **Закрой тупик `AuthorizationUnknown` — добавь сверку авторизации:**
   - Введи Value Object / enum `PspAuthorizeLookupOutcome` (например: `Authorized`, `Declined`, `NotFound`, `Unknown`) и добавь метод сверки авторизации в [`IPspClient`](../../../backend/services/Payment/src/Core/ProductsFlow.Payment.Domain/Abstractions/IPspClient.cs) (например, `LookupAuthorizationAsync`).
   - Реализуй в `PaymentAuthorization` метод:
     ```csharp
     public UnitResult<DomainError> ReconcileAuthorization(
         string key,
         PspAuthorizeLookupOutcome outcome,
         DateTimeOffset occurredAtUtc)
     ```
   - Зафиксируй чёткую таблицу переходов через кортежный `switch` по `(Status, outcome)`:
     - `AuthorizationUnknown` + `Authorized` → `Authorized`
     - `AuthorizationUnknown` + `Declined` или `NotFound` → `Declined` *(подумай, нужно ли в payload события различать причину — например, `reason`: `declined` vs `not_found`)*
     - `AuthorizationUnknown` + `Unknown` → остаётся `AuthorizationUnknown`
     - Что делать, если `ReconcileAuthorization` вызван с **тем же** `IdempotencyKey`, когда статус уже разрешился (`Authorized`, `Declined`, `Captured`, `Voided`, `CaptureUnknown`), и что делать, если передан **чужой** ключ — спроектируй симметрично с `ReconcileCapture` и обоснуй.

2. **Протяни явное время `occurredAtUtc` во все мутации агрегата:**
   - Методы `Void`, `Capture`, `ReconcileCapture`, `ReconcileAuthorization` должны принимать `DateTimeOffset occurredAtUtc` и валидировать `occurredAtUtc == default` ошибкой `PaymentErrors.InvalidTimestamp()` (так же, как это уже делает `Create`).
   - Нормализуй/сохраняй `OccurredOnUtc` в UTC (`occurredAtUtc.ToUniversalTime()`).

3. **Реализуй доменные события (`IDomainEvent`) и их накопление в `PaymentAuthorization`:**
   - Создай в `ProductsFlow.Payment.Domain/DomainEvents/` базовый `abstract record PaymentDomainEvent : IDomainEvent` (с `AggregateType => "payment_authorization"`, уникальным `EventId`, `AggregateId`, `OccurredOnUtc`, `EventType`) и конкретные `sealed record` для значимых фактов жизненного цикла.
   - Ориентир по событиям и версионированным именам (в стиле `ProductsFlow`):
     - `payment.authorized.v1` (при создании с `Success` **или** при успешной сверке `AuthorizationUnknown → Authorized`)
     - `payment.authorization_declined.v1` (при создании с `Decline` **или** при сверке `AuthorizationUnknown → Declined`)
     - `payment.authorization_unknown.v1` (при создании с `Timeout` — сигнал для планирования/наблюдаемости сверки)
     - `payment.voided.v1` (при фактическом переходе `Authorized → Voided`)
     - `payment.captured.v1` (при `Authorized → Captured` **или** `CaptureUnknown → Captured`)
     - `payment.capture_unknown.v1` (при `Authorized → CaptureUnknown`)
     - `payment.capture_reconciliation_cleared.v1` (или аналог — при возврате `CaptureUnknown → Authorized` после `NotFound`, чтобы зафиксировать факт снятия блокировки на новую попытку)
   - Пример формы payload (ориентир, без `PaymentMethodToken`!):
     ```json
     {
       "authorization_id": "guid",
       "idempotency_key": "capture-001",
       "amount": 125,
       "status": "Captured"
     }
     ```
   - Добавь на `PaymentAuthorization` публичное чтение накопленных событий `public IReadOnlyList<IDomainEvent> DomainEvents { get; }` и метод `public void ClearDomainEvents()`.
   - Строго соблюдай контракты, уже описанные в XML-комментариях `PaymentAuthorization`:
     - `Reconstitute(PaymentState)` создаёт агрегат с **пустым** списком `DomainEvents`;
     - `Snapshot()` **не очищает** `DomainEvents`.

### Шаг 4. Разбей реализацию на 2–3 маленьких шага (40–60 мин)
Не пытайся поменять всё за один гигантский заход. Двигайся инкрементально, чтобы проект компилировался и тесты проходили после каждого шага:
- **Итерация A:** контракты и сверка `AuthorizationUnknown` (`PspAuthorizeLookupOutcome`, расширение `IPspClient`, `ReconcileAuthorization`) + тесты на переходы.
- **Итерация B:** явное время `occurredAtUtc` во всех мутациях + актуализация существующих тестов.
- **Итерация C:** иерархия `PaymentDomainEvent : IDomainEvent`, накопление/очистка событий в агрегате + тесты на идемпотентность событий и отсутствие утечки токена.

*(Удобный приём: на каждую итерацию сначала допиши 2–3 падающих теста по краевым случаям, потом реализуй код, потом добейся зелёного `dotnet test`.)*

---

## Краевые случаи и сбои

1. **Идемпотентный повтор не плодит дубликат события:** повторный вызов `Void(sameKey, t2)`, `Capture(sameKey, ..., t2)` или `Reconcile*(sameKey, ..., t2)` после уже совершённого перехода возвращает `Success`, не меняет `Snapshot()` и **добавляет 0 событий** в `DomainEvents`.
2. **Серия `Unknown` при деградации PSP:** если воркер сверки 5 раз подряд получил `Unknown` и вызвал `ReconcileAuthorization` / `ReconcileCapture`, агрегат остаётся в `*Unknown`, возвращает `Success` и **не засоряет `DomainEvents` пятью одинаковыми событиями**.
3. **Защита порядка проверок (Fail-fast без частичных мутаций):** невалидный ключ (`null`/`""`/`" "`), невалидное время (`default`) или недопустимое состояние (`Capture` поверх `AuthorizationUnknown`, `Void` поверх `AuthorizationUnknown`, `Capture` с новым ключом поверх `CaptureUnknown`) возвращают `Failure`, **не меняют ни одного поля** и **не добавляют событий**.
4. **Разный `outcome` на идемпотентном повторе `Capture`:** обрати внимание на уже существующее поведение в [`PaymentCaptureReconciliationTests.cs`](../../../backend/tests/ProductsFlow.Domains.Tests/PaymentCaptureReconciliationTests.cs) — повтор `Capture(sameKey, ...)` после `CaptureUnknown` или `NotFound` не должен мутировать состояние и не должен эмитить событие.
5. **Безопасность (PII / Secret Leakage):** `PaymentMethodToken` **ни при каких условиях** не должен попадать ни в `ToPayload()`, ни в `ToString()` ни одного доменного события.
6. **Неизвестное значение enum (каст `(PspAuthorizeLookupOutcome)999`):** защищено `ArgumentOutOfRangeException` в `switch` без изменения состояния и без эмиссии событий.
7. **Часовой пояс `DateTimeOffset`:** передано время с ненулевым смещением (например, `+04:00`) — `OccurredOnUtc` в событии должен быть в UTC (`Offset == TimeSpan.Zero`).

---

## Критерии готовности и проверки

**Что должно работать в коде:**
- Решение компилируется без предупреждений nullable (`dotnet build backend/ProductsFlow.sln`), существующие тесты актуализированы под новый параметр `occurredAtUtc` и зелёные.
- `PaymentAuthorization` умеет разрешать `AuthorizationUnknown` через `ReconcileAuthorization`, соблюдая все инварианты конечного автомата.
- Все фактические переходы состояния (включая `Create`) порождают типизированные `IDomainEvent`, доступные через `DomainEvents` и очищаемые через `ClearDomainEvents()`.
- `Reconstitute` возвращает пустой `DomainEvents`; `Snapshot` не очищает `DomainEvents`; при любых отказах и идемпотентных повторах новые события не добавляются.
- Ни один `ToPayload()` и `ToString()` не содержит `PaymentMethodToken`.

**Unit-тест-кейсы, которые стоит написать в `backend/tests/ProductsFlow.Domains.Tests`:**
1. Полный цикл `AuthorizationUnknown`:
   - `Create(..., Timeout)` → статус `AuthorizationUnknown`, 1 событие `authorization_unknown`.
   - Блокировка `Void` и `Capture` из `AuthorizationUnknown` (ошибка, состояние и `DomainEvents` не изменились).
   - Повторные `ReconcileAuthorization(authKey, Unknown)` → `Success`, статус прежний, 0 новых событий.
   - `ReconcileAuthorization(wrongKey, Authorized)` → `Failure("authorization_not_found")`, 0 новых событий.
   - `ReconcileAuthorization(authKey, Authorized)` → `Authorized`, ровно 1 новое событие `authorized`; далее возможен `Capture` или `Void`.
   - `ReconcileAuthorization(authKey, Declined)` и `NotFound` → `Declined`, ровно 1 новое событие `authorization_declined`; повторный `ReconcileAuthorization(authKey, Authorized)` после финализации не переписывает статус и не эмитит событие.
2. Идемпотентность событий:
   - После `ClearDomainEvents()` повторные вызовы `Void(sameKey)`, `Capture(sameKey, ...)`, `ReconcileCapture(sameKey, ...)` оставляют `DomainEvents` пустым.
3. Контракт `Reconstitute` / `Snapshot` / `ClearDomainEvents`:
   - `Snapshot()` до и после `ClearDomainEvents()` не влияет на события; `Reconstitute(snapshot).DomainEvents` всегда пуст.
4. Валидация времени и утечка токена:
   - `default(DateTimeOffset)` отклоняется во всех мутирующих методах кодом `invalid_timestamp` без изменения состояния и без событий.
   - Не-UTC `DateTimeOffset` нормализуется в UTC в `OccurredOnUtc`.
   - Проверка по всем типам событий: сериализованный `ToPayload()` и `ToString()` не содержат строку `paymentMethodToken`.

### Шаг 5. Саморевью по чеклисту приёмки (10–15 мин)
Перед тем как нести код на ревью, пройди сам по двум разделам выше:
- **«Краевые случаи и сбои»:** на каждый пункт проверь — *«есть ли у меня тест, который поймает регрессию, если кто-то сломает эту строчку?»*.
- **«Критерии готовности и проверки»:** проверь сборку (`dotnet build backend/ProductsFlow.sln`), отсутствие nullable-предупреждений и зелёные тесты (`dotnet test`).

---

## Вопросы на подумать

1. **Проблема рассинхронизации часов (Clock Skew):** стоит ли в `PaymentAuthorization` требовать `occurredAtUtc >= CreatedAt`? Что произойдёт в реальном кластере Kubernetes, если `Create` выполнился на поде A, а `Capture` через 20 мс — на поде B, у которого часы отстают на 50 мс по NTP?
2. **Семантика `CaptureUnknown` vs `AuthorizationUnknown`:** почему в существующем коде при `CaptureUnknown` + новый ключ возвращается специальная ошибка `capture_pending_reconciliation`, а при `AuthorizationUnknown` + попытка `Capture` или `Void` — стоит ли возвращать общий `invalid_authorization_state` или выделить отдельную доменную ошибку (и как на это отреагирует клиент/оркестратор саги: ретраить или падать)?
3. **Утечка контракта наружу:** `PaymentAuthorization` сейчас отдаёт `IReadOnlyList<IDomainEvent> DomainEvents`. Как гарантировать на уровне C# (инкапсуляции), что вызывающий код не сможет привести `DomainEvents` к `List<IDomainEvent>` и руками дописать туда чужое событие или очистить его в обход `ClearDomainEvents()`?

### Шаг 6. Staff-ревью со мной и финальная защита (15–20 мин)
Пишешь мне: **«Готово, проверь»** (или задаёшь конкретный вопрос по ходу, если застрял на каком-то краевом случае — я дам наводку без спойлера готового решения).  
Я:
- прочитаю твои изменения прямо в репозитории;
- разберу баги, скрытые гонки/краевые случаи, стиль C# и архитектурные trade-offs;
- при необходимости дам короткий список точечных правок (как в настоящем PR);
- обсужу с тобой твои ответы на **«Вопросы на подумать»** и 4–5 предложений бизнес-нарратива из Шага 2.

---

## Конспект по итогам работы

### Шаг 7. Личный конспект руками (10–15 мин)
После закрытия ревью запиши короткий конспект **своими словами** (не копипастом из задания или `site`) — например, в тетрадь или в отдельный файл рядом (`docs/practice/payment/notes/01-notes.md`):
- **Проблема и паттерн:** какая проблема распределённых систем решалась и почему наивное решение ломается в проде.
- **Архитектурные решения и компромиссы:** какие инварианты заложил в агрегат, какую цену за них платим и когда этот подход избыточен.
- **C# / .NET приёмы:** какие конструкции языка/библиотеки применил (`record`, кортежный `switch`, явный `DateTimeOffset`, инкапсуляция коллекции и т. д.) и что они упростили или защитили на этапе компиляции.
- **Грабли и краевые случаи:** на чём споткнулся при реализации или тестировании, чтобы не повторить это в реальном проекте.
- **Готовый питч (4–5 предложений):** финальная версия рассказа для архитектурного ревью и интервью (*Контекст и риск → Решение → Подводный камень → Эффект*).

---
## Design Review: конечный автомат `PaymentAuthorization`, события и инварианты

### 1. Полная таблица переходов

Обозначения ключа:
- `sameKey` — пришёл тот же идемпотентный ключ текущей операции (`AuthorizedKey` / `CaptureKey` / `VoidKey` — в зависимости от стадии).
- `newKey` — пришёл новый ключ (отличный от зафиксированного для текущей фазы).
- `anyKey` — ключ не меняет исход (например, при уже завершённом состоянии или проверке статуса).

| Текущий статус | Действие / Outcome | Ключ | Новый статус \| Ошибка | Событие (`0` или тип) |
| :--- | :--- | :--- | :--- | :--- |
| `None` (создание) | `Authorize(Succeeded)` | `anyKey` | `Authorized` | `PaymentAuthorized` |
| `None` (создание) | `Authorize(Declined)` | `anyKey` | `Declined` | `PaymentAuthorizationDeclined` |
| `None` (создание) | `Authorize(TimedOut / Unknown)` | `anyKey` | `AuthorizationUnknown` | `PaymentAuthorizationUnknown` |
| `Authorized` | `Authorize` (повтор/ретрай) | `sameKey` | `Authorized` (идемпотентно) | `0` |
| `Authorized` | `Authorize` (новая попытка) | `newKey` | Ошибка: `authorization_already_active` | `0` |
| `Authorized` | `Capture(Succeeded)` | `anyKey` | `Captured` | `PaymentCaptured` |
| `Authorized` | `Capture(Declined / Failed)` | `anyKey` | `Authorized` (остаётся холд) \| Ошибка: `capture_declined` | `PaymentCaptureFailed` |
| `Authorized` | `Capture(TimedOut / Unknown)` | `anyKey` | `CaptureUnknown` | `PaymentCaptureUnknown` |
| `Authorized` | `Void(Succeeded)` | `anyKey` | `Voided` | `PaymentAuthorizationVoided` |
| `Authorized` | `Void(Failed / TimedOut)` | `anyKey` | `Authorized` \| Ошибка: `void_failed` (или `VoidUnknown`) | `0` (или `PaymentVoidFailed`) |
| `Declined` | `Authorize` | `sameKey` | `Declined` (идемпотентно) | `0` |
| `Declined` | `Authorize` | `newKey` | Ошибка: `authorization_declined_final` | `0` |
| `Declined` | `Capture` / `Void` | `anyKey` | Ошибка: `invalid_authorization_state` | `0` |
| `AuthorizationUnknown` | `Reconcile(Authorized)` (сверка: холд есть) | `sameKey` | `Authorized` | `PaymentAuthorized` *(если ещё не эмитилось)* |
| `AuthorizationUnknown` | `Reconcile(NotFound / Declined)` (сверка: холда нет) | `sameKey` | `Declined` | `PaymentAuthorizationDeclined` |
| `AuthorizationUnknown` | `Reconcile(StillUnknown / Timeout)` | `sameKey` | `AuthorizationUnknown` | `0` |
| `AuthorizationUnknown` | `Authorize` | `sameKey` | `AuthorizationUnknown` | `0` |
| `AuthorizationUnknown` | `Authorize` | `newKey` | Ошибка: `authorization_reconciliation_required` | `0` |
| `AuthorizationUnknown` | `Capture` / `Void` | `anyKey` | Ошибка: `authorization_pending_reconciliation` | `0` |
| `CaptureUnknown` | `Reconcile(Captured)` (сверка: списание прошло) | `sameKey` | `Captured` | `PaymentCaptured` *(если ещё не эмитилось)* |
| `CaptureUnknown` | `Reconcile(NotCaptured / Released)` (сверка: списания не было) | `sameKey` | `Authorized` | `PaymentCaptureFailed` |
| `CaptureUnknown` | `Reconcile(StillUnknown / Timeout)` | `sameKey` | `CaptureUnknown` | `0` |
| `CaptureUnknown` | `Capture` | `sameKey` | `CaptureUnknown` | `0` |
| `CaptureUnknown` | `Capture` | `newKey` | Ошибка: `capture_pending_reconciliation` | `0` |
| `CaptureUnknown` | `Void` | `anyKey` | Ошибка: `capture_pending_reconciliation` *(нельзя отменить холд до выяснения судьбы списания)* | `0` |
| `Captured` | `Capture` | `sameKey` | `Captured` (идемпотентно) | `0` |
| `Captured` | `Capture` | `newKey` | Ошибка: `already_captured` | `0` |
| `Captured` | `Authorize` / `Void` | `anyKey` | Ошибка: `invalid_authorization_state` | `0` |
| `Voided` | `Void` | `sameKey` | `Voided` (идемпотентно) | `0` |
| `Voided` | `Authorize` / `Capture` / `Void(newKey)` | `anyKey` | Ошибка: `invalid_authorization_state` | `0` |

---

### 2. Предварительные ответы на «Вопросы на подумать»

#### 1. Clock Skew и проверка `occurredAtUtc >= CreatedAt`

- **Стоит ли требовать строгое `occurredAtUtc >= CreatedAt` в доменном методе?**
  Нет, жёстко запрещать переход из-за `occurredAtUtc < CreatedAt` в домене опасно. В распределённой системе `occurredAtUtc` — это метка времени события или факта (или прихода ответа), а `CreatedAt` — локальное время создания сущности или агрегата.
- **Что произойдёт в Kubernetes при `Create` на поде A и `Capture` через 20 мс на поде B с отставанием часов на 50 мс?**
  Если `Create` случился в `12:00:00.100Z` на поде A, а `Capture` через 20 мс попал на под B, чьи часы отстают на 50 мс (`12:00:00.070Z`), то проверка `occurredAtUtc < CreatedAt` ложно забракует валидный переход (`0.070 < 0.100`). В реальном кластере Kubernetes дрейф часов между узлами в десятки миллисекунд — нормальное явление даже при настроенном NTP/chrony.
- **Как сделать правильно:**
  Доверять порядку состояний и переходов конечного автомата (и ключам идемпотентности / версиям), а не сравнивать сырые часы разных узлов с точностью до миллисекунд. Грубые расхождения часов лучше отслеживать метриками и алертами.

#### 2. `CaptureUnknown` vs `AuthorizationUnknown`: ошибки и реакция саги

- **Зачем `capture_pending_reconciliation` при `CaptureUnknown` + новый ключ:**
  На этапе `Capture` мы уже вплотную подошли к границе необратимости (`Pivot` — фактическое списание денег). Пока исход `Capture` не выяснен, нельзя открывать новую ветку списания с другим ключом или делать `Void`, иначе легко получить двойное списание или расхождение с банком. `capture_pending_reconciliation` явно сигнализирует, что сначала нужно завершить сверку текущего `Capture` по старому ключу.
- **Общий `invalid_authorization_state` или отдельная ошибка при `AuthorizationUnknown` + `Capture`/`Void`:**
  Для оркестратора саги полезнее выделять состояние незавершённой сверки, чтобы не запускать преждевременную компенсацию или ошибочный отказ.
- **Как реагирует клиент / оркестратор саги:**
  На `*_pending_reconciliation` при команде `Capture` или `Void` сага не должна считать это фатальным провалом сделки и сразу компенсировать заказ, а также не должна долбить команду без сверки — нужно дождаться результата сверки по стабильному ключу. На финальный отказ (`Declined`) сага идёт по ветке компенсаций до `Pivot`.

#### 3. Защита `DomainEvents` от мутации снаружи в C#

Если вернуть наружу `IReadOnlyList<IDomainEvent>`, внутри которого лежит приватный `List<IDomainEvent>`, вызывающий код может привести коллекцию к `List<IDomainEvent>` и попытаться вызвать `.Add(...)` или `.Clear()` в обход контракта агрегата.

Как защитить на уровне C#:
1. Хранить внутри приватный `List<IDomainEvent> _domainEvents = [];`, а наружу отдавать обёртку `ReadOnlyCollection<IDomainEvent>` через `_domainEvents.AsReadOnly()`.
2. Очистку событий (`ClearDomainEvents()`) разрешать только явным методом самого агрегата после фиксации событий в Outbox/UnitOfWork.

```csharp
private readonly List<IDomainEvent> _domainEvents = [];

// Возвращает ReadOnlyCollection<IDomainEvent>, а не сам List<T>:
// каст к List<IDomainEvent> не даст доступа к внутреннему списку.
public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

protected void RaiseDomainEvent(IDomainEvent domainEvent) =>
    _domainEvents.Add(domainEvent);

public void ClearDomainEvents() =>
    _domainEvents.Clear();
```

---

### 3. Зафиксированные решения по Design Review (до написания кода)

1. **`AuthorizationUnknown` + `Capture` / `Void` → ошибка `authorization_pending_reconciliation`:**
   - Выделяем отдельный код ошибки вместо общего `invalid_authorization_state`.
   - Сага и вызывающий сервис по этому коду понимают, что авторизация в неопределённом состоянии и требует сверки по стабильному ключу, а не немедленного провала всей сделки или ошибочной компенсации.
2. **`Declined` + `Authorize` с `newKey` → ошибка `authorization_declined_final` (новая попытка / агрегат):**
   - На текущем агрегате повторную авторизацию с новым ключом запрещаем и возвращаем `authorization_declined_final`.
   - Новая попытка оплаты с новым идемпотентным ключом оформляется как новая попытка/агрегат, сохраняя аудит и историю отклонений без смешивания состояний.
3. **Команда `Authorize` / `Capture` с `sameKey` в состоянии `*Unknown` → остаёмся в `*Unknown`, сверка снаружи агрегата:**
   - Агрегат не ходит в платёжный шлюз сам: доменная модель остаётся чистой, детерминированной и не зависит от сетевых вызовов.
   - При повторной команде с `sameKey` агрегат остаётся в `AuthorizationUnknown` / `CaptureUnknown` и не порождает дублирующих событий (`0` событий), а проверку у провайдера выполняет фоновый воркер сверки / оркестратор саги.
