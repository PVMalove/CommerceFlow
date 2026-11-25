# Архитектурные ориентиры для рефакторинга ProductsFlow

Дата анализа: 22 ноября 2026 года. [Готовый промпт](productsflow-refactoring-prompt.md).

После анализа пользователь согласовал введение Event Sourcing. Промпт обновлён; первый реализованный этап и его границы описаны в [отдельном документе](event-sourcing.md). Ниже сохранены результаты первоначального статического анализа примеров.

## Объём и метод

Прочитаны все 68 `.csproj` в шести каталогах `dx3mirror`, проверены их непосредственные ProjectReference и пакеты. Каталогизирован 541 C#-файл вне `bin`, `obj`, `.git` и каталогов `Migrations`. Подробно просмотрены характерные цепочки Domain → Application → persistence/host, фабрики значений, обработчики, регистрации и state machine. Это статический анализ архитектуры с выборочным чтением реализаций; решения-примеры не собирались и не запускались. Поведение всех их сценариев и полнота тестов не подтверждались.

[Полная инвентаризация всех C#-проектов](reference-inventory.json) содержит путь каждого проекта, его ссылки и пакеты. Отсутствующий TargetFramework непосредственно в csproj может наследоваться из Directory.Build.props.

| Каталог | .csproj | C#-файлы | Файлы с `///` | Практическая роль |
| --- | ---: | ---: | ---: | --- |
| DDD-Example-master | 10 | 74 | 71 | Предметная модель, value objects, документирование, EF-конфигурации |
| EventSourcingExample-master | 16 | 64 | 28 | История событий, replay, версии и проекции |
| Pintererst | 12 | 112 | 103 | Группировка сценариев, отдельные handlers/validators, внешнее хранилище |
| UdalyHerezDen | 9 | 75 | 74 | MassTransit saga, корреляция, состояние и таймауты |
| Warehouse | 14 | 140 | 0 | CSharpFunctionalExtensions, ошибки, CQRS и модули |
| chat-signalr-testovoe | 7 | 76 | 26 | DI транспортных адаптеров, конфигурации EF и внедряемое время |

Число файлов с `///` не является процентом документированных публичных членов. В частности, Warehouse полезен для Result и value objects, но не даёт образца XML-документации: в изученном исходном наборе таких комментариев нет.

## Что брать из каждого проекта

### Warehouse

Брать: разделение Domain/Application/Infrastructure/Presentation/Contracts; предметные идентификаторы и value objects; Result; фабрики ошибок; отдельные конфигурации EF; команды и запросы, сгруппированные по операциям. Разделение read/write моделей полезно там, где оно отвечает реальным запросам.

Проверяемые примеры:

- [Name.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/Warehouse/src/Shared/Warehouse.SharedKernel/ValueObjects/Name.cs)
- [Errors.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/Warehouse/src/Shared/Warehouse.SharedKernel/Models/Errors/Errors.cs)
- [WarehouseConfiguration.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/Warehouse/src/WarehouseManagement/Warehouse.WarehouseManagement.Infrastructure/Configurations/Write/WarehouseConfiguration.cs)
- [CreateWarehouseHandler.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/Warehouse/src/WarehouseManagement/Warehouse.WarehouseManagement.Application/Features/Command/Warehouse/Create/CreateWarehouseHandler.cs)

Не переносить автоматически: `_` перед приватными полями, публичные конструкторы агрегатов без фабрик и обращения к `.Value` без локально доказанного успеха. Warehouse.Web собирает несколько модулей в одном процессе; это не образец независимого развёртывания микросервисов. Его организацию модулей нужно адаптировать к границам сервисов ProductsFlow.

### DDD-Example-master

Брать: предметные операции агрегата, типы ContractId/Quantity/дат, выделенные EF-конфигурации, отделение command от handler, русскую документацию инвариантов.

- [UnloadingContract.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/DDD-Example-master/src/ContractProcessing/Domain/Aggregates/UnloadingContract.cs)
- [Quantity.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/DDD-Example-master/src/ContractProcessing/Domain/ValueObjects/Quantity.cs)
- [UnloadingContractConfiguration.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/DDD-Example-master/src/ContractProcessing/Infrastructures/Common/Contexts/Configurations/UnloadingContractConfiguration.cs)
- [TransactionalExecutor.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/DDD-Example-master/src/Utilities/DbContextSettings/Transactionals/TransactionalExecutor.cs)

Не переносить: `ICollection`, открывающую внутренний список агрегата; исключения для ожидаемых бизнес-отказов вместо согласованного Result; ссылку Application на Infrastructure. Наличие общего TransactionalExecutor не разрешает повторять произвольный внешний эффект внутри execution strategy. Этот проект и UdalyHerezDen имеют близкую предметную модель; их нельзя считать двумя независимыми подтверждениями качества одного решения.

### UdalyHerezDen

Брать: отдельные state machine и сохраняемое состояние; CorrelationId; явные состояния/события; хранение TimeoutTokenId; EF-конфигурацию состояния; настройку retry/outbox как исходный архитектурный ориентир.

- [UnloadingContractStateMachine.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/UdalyHerezDen/src/ContractProcessing/Applications/AppServices/Sagas/UnloadingContractStateMachine.cs)
- [UnloadingContractState.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/UdalyHerezDen/src/ContractProcessing/Infrastructures/Sagas/UnloadingContractState.cs)
- [UnloadingContractStateConfiguration.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/UdalyHerezDen/src/ContractProcessing/Infrastructures/Common/Contexts/Configurations/UnloadingContractStateConfiguration.cs)
- [MassTransitSagaExtensions.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/UdalyHerezDen/src/Utilities/MassTransitSettings/MassTransitSagaExtensions.cs)

Ограничения: в MassTransitSagaExtensions присутствует вложенная повторная регистрация AddMassTransit. В state machine есть вспомогательная обработка таймаута-заглушка, а создание и отмена расписания требуют отдельной проверки согласованности. В промпт включены требования надёжности, но не утверждение, что этот пример их уже доказывает. XML-комментарии здесь систематичны, однако встречаются пустые param и неточные описания; копировать их без проверки нельзя.

### EventSourcingExample-master

Брать: различие подтверждённой версии и буфера новых событий, восстановление без повторной генерации событий, ordered replay, отдельный event store и проекцию. Composite key `(AggregateId, Version)` в EF-конфигурации — значимая часть контроля конкуренции.

- [AggregateRoot.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/EventSourcingExample-master/src/Shared/Core/AggregateRoot.cs)
- [PaymentEventStoreProvider.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/EventSourcingExample-master/src/PaymentService/Persistence/Providers/PaymentEventStoreProvider.cs)
- [PaymentStoreConfiguration.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/EventSourcingExample-master/src/PaymentService/Infrastructures/Contexts/Configurations/PaymentStoreConfiguration.cs)
- [WalletDepositCommandHandler.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/EventSourcingExample-master/src/PaymentService/Handlers/Commands/WalletDeposit/WalletDepositCommandHandler.cs)

Не переносить Event Sourcing на все агрегаты без предметного требования. Проверка Max(Version) перед вставкой сама по себе не решает гонку; нужны ограничение БД и обработка конфликта. Прямой вызов topic.Produce рядом с записью событий не доказывает атомарность с БД. В Core/Contracts присутствуют инфраструктурные пакеты; это не целевое направление зависимостей ProductsFlow. Два migration-csproj ссылаются на отсутствующий Example.Common.Contracts.csproj.

### Pintererst

Брать: организация сценариев по Contexts/Files/Commands/UploadFile; отдельные request/handler/validator; IFileService и внедрение IMinioClient/Options; вынесение инфраструктурных обязанностей и общей обработки запросов.

- [UploadFileRequestHandler.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/Pintererst/src/FileArchive/Applications/Handlers/Contexts/Files/Commands/UploadFile/UploadFileRequestHandler.cs)
- [FileService.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/Pintererst/src/FileArchive/Applications/AppServices/Contexts/Files/Services/FileService.cs)
- [TransactionalBehavior.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/Pintererst/src/ExtensionSettings/Cqrs/Behaviors/TransactionalBehavior.cs)
- [ValidationRequestBehavior.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/Pintererst/src/ExtensionSettings/Cqrs/Behaviors/ValidationRequestBehavior.cs)

Не копировать лишнее число проектов, собственный платформенный framework и Wolverine ради одинакового оформления. Minio-клиент в AppServices следует адаптировать к границе Infrastructure ProductsFlow. Общий catch(Exception), преобразующий в том числе отмену, не переносится: отмена должна сохранять свою семантику. В Cqrs есть ProjectReference на отсутствующий инфраструктурный проект; сквозная работоспособность примера не подтверждена.

### chat-signalr-testovoe

Брать избирательно: DI сервисов, тонкие контроллеры/Hub, абстракцию времени и классы EF-конфигураций.

- [ChatHub.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/chat-signalr-testovoe/src/backend/Chat.API/Hubs/ChatHub.cs)
- [MessageService.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/chat-signalr-testovoe/src/backend/Chat.Application/Services/MessageService.cs)
- [DbContextRegistrationExtension.cs](/home/malove/Projects/Code/WebApiDemo/dx3mirror/chat-signalr-testovoe/src/backend/Chat.Infrastructure/Data/Configurations/RegistrationExtension/DbContextRegistrationExtension.cs)
- [README.md](/home/malove/Projects/Code/WebApiDemo/dx3mirror/chat-signalr-testovoe/README.md)

Не брать за целевой Domain: ChatRoom/User/Message являются моделями с публичными setter; README прямо описывает намеренно анемичную модель и отсутствие валидаторов/тестов. Application ссылается на Infrastructure. Единственный найденный MessageServiceTests.cs пуст, а Chat.Tests.csproj не ссылается на прикладные проекты. Наличие проекта Tests не означает покрытие поведения.

## Только подтверждённый код автора в CheckEnterprises.API

Git HEAD при анализе: `5d888817657c1fb2ed06fef4defbe81e0834e1dc`. Идентичность автора — `Pavel Malove`, связанная в истории с PVMalove. Полная история монорепозитория не использовалась как доказательство авторства произвольных файлов API.

Метод: `git shortlog` с ограничением пути, затем `git blame -w --line-porcelain HEAD -- <путь>` для каждого C#-файла API. В Git каталог называется `Services/CheckEnterprises`, в рабочем дереве — `Services/checkEnterprises`; это учтено без переименования каталогов.

Результат: 104 C#-файла в снимке API; строки Pavel Malove найдены в 49 файлах, всего 1305 строк, включая комментарии и пустые строки. 34 файла целиком атрибутированы ему в текущем blame; 15 смешанные. Blame отражает последнюю атрибуцию строк, а не доказательство оригинального авторства скопированного кода.

У 48 из 49 файлов рабочее содержимое совпадает с HEAD после нормализации BOM/переносов строк. Один отличается: `Endpoints/LeasingSubjects/CreateLeasingSubjects/CreateLeasingSubjects.cs`. Неподтверждённые рабочие изменения этого файла не использовались; для него учитывался только HEAD. Файлы вне API, включая реализации Domain/Application проекта AsketWebApi, не анализировались как авторский эталон.

Подтверждённые полезные приёмы:

- Endpoint-класс отвечает за один маршрут и реализует IEndpoint; endpoint-типы регистрируются через DI, затем map выполняется централизованно.
- Request преобразуется в отдельную команду; endpoint вызывает обработку и адаптирует Result, не исполняет предметный сценарий самостоятельно.
- В GetCheckEnterprise CancellationToken передаётся в ISender.
- Преобразования Result и ошибок в HTTP вынесены в общий адаптер.
- Program делегирует регистрацию слоёв, OpenAPI и наблюдаемости composition root.

При адаптации сохраняются текущие требования ProductsFlow. В авторском ApiResponse.cs несколько публичных типов, встречаются статические бизнес-смежные утилиты; это не отменяет правила «один публичный тип — один файл» и сервисов через DI. Формат result/errors не заменяет существующий wire-контракт ProductsFlow. В авторском middleware фактический Path и trace ID добавляются в metric tags; для нового кода промпт требует ограниченные labels и отдельную корреляцию через tracing/логи.

### Реестр атрибуции

Ссылки указывают на рабочие пути для навигации; доказательство авторства относится к указанному Git HEAD. Для смешанных файлов указаны только диапазоны строк автора, не весь файл. Пустые строки внутри диапазонов также посчитаны.

| Файл API | Строки автора / всего | Подтверждённые диапазоны HEAD |
| --- | ---: | --- |
| [Apis/CheckEnterprisesApi.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Apis/CheckEnterprisesApi.cs) | 70 / 310 | 2, 6–10, 12, 14–15, 52–55, 61–62, 74–75, 77–78, 84–85, 91, 95–96, 122–125, 184–185, 191–192, 195–196, 203–204, 208–209, 212–213, 222–223, 246–247, 251–252, 266–267, 270–271, 281–284, 287–290, 292–293, 296–300, 302–303, 307–309 |
| [AssemblyReference.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/AssemblyReference.cs) | 8 / 8 | 1–8 |
| [AutoMapper/CheckEnerpriseProfile.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/AutoMapper/CheckEnerpriseProfile.cs) | 2 / 92 | 3, 83 |
| [Endpoints/CheckEnterprises/AutoAccreditationSupplierSecurityDepartment/AutoAccreditationSupplierSecurityDepartment.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckEnterprises/AutoAccreditationSupplierSecurityDepartment/AutoAccreditationSupplierSecurityDepartment.cs) | 30 / 30 | 1–30 |
| [Endpoints/CheckEnterprises/GetCheckEnterprise.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckEnterprises/GetCheckEnterprise.cs) | 28 / 28 | 1–28 |
| [Endpoints/CheckEnterprises/IsCheckStandart.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckEnterprises/IsCheckStandart.cs) | 2 / 28 | 5, 20 |
| [Endpoints/CheckEnterprises/UpdateCheckEnterprise/UpdateCheckEnterprise.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckEnterprises/UpdateCheckEnterprise/UpdateCheckEnterprise.cs) | 24 / 24 | 1–24 |
| [Endpoints/CheckEnterprises/UpdateCheckEnterprise/UpdateCheckEnterpriseRequest.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckEnterprises/UpdateCheckEnterprise/UpdateCheckEnterpriseRequest.cs) | 81 / 81 | 1–81 |
| [Endpoints/CheckEnterprises/ValidationBeforeUpdateCheckEnterprise/ValidationBeforeUpdateCheckEnterprise.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckEnterprises/ValidationBeforeUpdateCheckEnterprise/ValidationBeforeUpdateCheckEnterprise.cs) | 28 / 28 | 1–28 |
| [Endpoints/CheckEnterprises/ValidationBeforeUpdateCheckEnterprise/ValidationBeforeUpdateCheckEnterpriseRequest.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckEnterprises/ValidationBeforeUpdateCheckEnterprise/ValidationBeforeUpdateCheckEnterpriseRequest.cs) | 20 / 20 | 1–20 |
| [Endpoints/CheckGuarantors/GetNaturalPersonByCheckEnterprise.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckGuarantors/GetNaturalPersonByCheckEnterprise.cs) | 30 / 30 | 1–30 |
| [Endpoints/CheckGuarantors/GetSuppliersFromCheck.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/CheckGuarantors/GetSuppliersFromCheck.cs) | 5 / 30 | 6, 10, 20–21, 26 |
| [Endpoints/LeasingSubjects/AddLeasingSubjectScheduledTime.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/AddLeasingSubjectScheduledTime.cs) | 2 / 29 | 5, 20 |
| [Endpoints/LeasingSubjects/CreateLeasingSubjects/CreateLeasingSubjects.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/CreateLeasingSubjects/CreateLeasingSubjects.cs) | 25 / 25 | 1–25 |
| [Endpoints/LeasingSubjects/CreateLeasingSubjects/CreateLeasingSubjectsRequest.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/CreateLeasingSubjects/CreateLeasingSubjectsRequest.cs) | 12 / 12 | 1–12 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectApprovedParameters.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectApprovedParameters.cs) | 21 / 21 | 1–21 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectById.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectById.cs) | 23 / 25 | 1–13, 16–25 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectDefaultApprovedParameters.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectDefaultApprovedParameters.cs) | 20 / 20 | 1–20 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectHaveApprovedParameters.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectHaveApprovedParameters.cs) | 20 / 20 | 1–20 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectSuppliers.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectSuppliers.cs) | 1 / 30 | 21 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectsApprovedParametersByCheckId.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectsApprovedParametersByCheckId.cs) | 20 / 20 | 1–20 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectsByCheckId.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectsByCheckId.cs) | 16 / 16 | 1–16 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectsByIds.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectsByIds.cs) | 3 / 30 | 6, 20–21 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectsIds.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectsIds.cs) | 1 / 25 | 4 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectsNamesByCheckId.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectsNamesByCheckId.cs) | 16 / 16 | 1–16 |
| [Endpoints/LeasingSubjects/GetLeasingSubjectsWithAdditionalDataByCheckId.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/GetLeasingSubjectsWithAdditionalDataByCheckId.cs) | 16 / 16 | 1–16 |
| [Endpoints/LeasingSubjects/LeasingSubjectApprovedParameters.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/LeasingSubjectApprovedParameters.cs) | 29 / 29 | 1–29 |
| [Endpoints/LeasingSubjects/UpdateLeasingSubjects/UpdateLeasingSubjects.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/UpdateLeasingSubjects/UpdateLeasingSubjects.cs) | 26 / 26 | 1–26 |
| [Endpoints/LeasingSubjects/UpdateLeasingSubjects/UpdateLeasingSubjectsRequest.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/UpdateLeasingSubjects/UpdateLeasingSubjectsRequest.cs) | 12 / 12 | 1–12 |
| [Endpoints/LeasingSubjects/UpdateLeasingSubjectsCessionData/UpdateLeasingSubjectsCessionData.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/UpdateLeasingSubjectsCessionData/UpdateLeasingSubjectsCessionData.cs) | 26 / 26 | 1–26 |
| [Endpoints/LeasingSubjects/UpdateLeasingSubjectsCessionData/UpdateLeasingSubjectsCessionDataRequest.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/LeasingSubjects/UpdateLeasingSubjectsCessionData/UpdateLeasingSubjectsCessionDataRequest.cs) | 13 / 13 | 1–13 |
| [Endpoints/PackagesDocuments/VerifyRequiredDocumentsCompleteness/VerifyRequiredDocumentsCompleteness.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/PackagesDocuments/VerifyRequiredDocumentsCompleteness/VerifyRequiredDocumentsCompleteness.cs) | 28 / 28 | 1–28 |
| [Endpoints/PackagesDocuments/VerifyRequiredDocumentsCompleteness/VerifyRequiredDocumentsCompletenessRequest.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/PackagesDocuments/VerifyRequiredDocumentsCompleteness/VerifyRequiredDocumentsCompletenessRequest.cs) | 15 / 15 | 1–15 |
| [Endpoints/Tags.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/Tags.cs) | 7 / 9 | 1–6, 9 |
| [Endpoints/UsedSaleDepartment/ResetUsedSaleDepartmentReadyState.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/UsedSaleDepartment/ResetUsedSaleDepartmentReadyState.cs) | 1 / 28 | 20 |
| [Endpoints/UsedSaleDepartment/SendForManualUsedDepartmentCheck.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/UsedSaleDepartment/SendForManualUsedDepartmentCheck.cs) | 1 / 31 | 22 |
| [Endpoints/UsedSaleDepartment/SetUsedSaleDepartmentAutoClose.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Endpoints/UsedSaleDepartment/SetUsedSaleDepartmentAutoClose.cs) | 2 / 29 | 5, 20 |
| [Extensions/CustomServicesExtensions.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/CustomServicesExtensions.cs) | 37 / 37 | 1–37 |
| [Extensions/Endpoints/EndpointExtensions.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/Endpoints/EndpointExtensions.cs) | 44 / 44 | 1–44 |
| [Extensions/Endpoints/IEndpoint.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/Endpoints/IEndpoint.cs) | 6 / 6 | 1–6 |
| [Extensions/Extensions.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/Extensions.cs) | 18 / 71 | 1, 7–8, 11, 49–54, 59, 61, 64–69 |
| [Extensions/Monitoring/OpenTelemetryMetricsExtensions.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/Monitoring/OpenTelemetryMetricsExtensions.cs) | 28 / 28 | 1–28 |
| [Extensions/OpenApi/ConfigureOpenApiOptions.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/OpenApi/ConfigureOpenApiOptions.cs) | 151 / 151 | 1–151 |
| [Extensions/OpenApi/OpenApiExtensions.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/OpenApi/OpenApiExtensions.cs) | 72 / 72 | 1–72 |
| [Extensions/Results/ApiResponse.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/Results/ApiResponse.cs) | 44 / 44 | 1–44 |
| [Extensions/Results/ErrorListExtensions.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/Results/ErrorListExtensions.cs) | 24 / 24 | 1–24 |
| [Extensions/Results/MinimalApiResultExtensions.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Extensions/Results/MinimalApiResultExtensions.cs) | 80 / 80 | 1–80 |
| [Middlewares/ErrorHandlingMiddleware.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Middlewares/ErrorHandlingMiddleware.cs) | 98 / 98 | 1–98 |
| [Program.cs](/home/malove/Projects/Code/Work/AsketWebApi/Services/checkEnterprises/CheckEnterprises.API/Program.cs) | 19 / 29 | 2–4, 6–7, 9–12, 14–17, 19–22, 25, 28 |

## Итог для промпта

Целевой стиль — строгие границы микросервисов, предметные агрегаты и value objects, CSharpFunctionalExtensions, именованные фабрики ошибок, отдельные сценарии Application, EF-конфигурации и реальные транзакции, DI, тонкие endpoint-классы, сохраняемая MassTransit saga и содержательные XML-комментарии. Эти требования составлены из проверенных фрагментов и явных пожеланий пользователя; они не описывают ни один пример как полностью готовый производственный шаблон.

В рамках первоначального анализа были созданы только материалы и промпт, без изменения исходных примеров и бизнес-кода; сборки и тесты тогда не запускались. Последующее внедрение Event Sourcing описано в отдельном документе выше.
