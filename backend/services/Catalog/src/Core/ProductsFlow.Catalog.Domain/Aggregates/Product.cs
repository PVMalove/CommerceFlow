using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Catalog.Domain.Services;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.Aggregates;

/// <summary>
/// Event-sourced корень агрегата товара, наследующий идентичность от <see cref="EventSourcedAggregate{TId, TEvent}"/>.
/// Хранит состояние единой значимой структурой <see cref="ProductStateData"/> inline (без россыпи мутируемых <c>private set</c>-свойств)
/// и вычисляет все переходы через чистую функцию <see cref="ProductStateEvolver"/>.
/// </summary>
public sealed class Product : EventSourcedAggregate<ProductId, ProductDomainEvent>
{
    /// <summary>
    /// Каноническое имя типа агрегата в потоке Event Sourcing и маршрутизации событий.
    /// </summary>
    public const string AggregateTypeName = "Product";

    private ProductStateData state;

    private Product(ProductId id) : base(id)
    {
    }

    /// <summary>
    /// Проверенное название товара.
    /// </summary>
    public ProductName Name => this.state.Name;

    /// <summary>
    /// Описание товара.
    /// </summary>
    public string Description => this.state.Description;

    /// <summary>
    /// Точная неотрицательная цена товара в рублях.
    /// </summary>
    public ProductPrice Price => this.state.Price;

    /// <summary>
    /// Проверенная категория товара.
    /// </summary>
    public ProductCategory Category => this.state.Category;

    /// <summary>
    /// Строго типизированный идентификатор владельца товара.
    /// </summary>
    public OwnerId OwnerId => this.state.OwnerId;

    /// <summary>
    /// Текущий жизненный статус товара.
    /// </summary>
    public ProductStatus Status => this.state.Status;

    /// <summary>
    /// Признак активного состояния товара на витрине.
    /// </summary>
    public bool IsActive => this.state.IsActive;

    /// <summary>
    /// Признак терминального удаления; история удалённого товара сохраняется.
    /// </summary>
    public bool IsDeleted => this.state.IsDeleted;

    /// <summary>
    /// Монотонная версия изменений для поисковой проекции; возрастает при каждой мутации.
    /// </summary>
    public SearchRevision SearchRevision => this.state.SearchRevision;

    /// <summary>
    /// Явно зафиксированное время создания товара в UTC.
    /// </summary>
    public DateTimeOffset CreatedAtUtc => this.state.CreatedAtUtc;

    /// <summary>
    /// Создаёт новый активный товар из проверенных объектов-значений и фиксирует событие создания.
    /// </summary>
    /// <param name="id">Непустой идентификатор товара.</param>
    /// <param name="name">Проверенное название товара.</param>
    /// <param name="description">Описание товара (не может быть <c>null</c>).</param>
    /// <param name="price">Проверенная цена товара.</param>
    /// <param name="category">Проверенная категория товара.</param>
    /// <param name="ownerId">Непустой идентификатор владельца.</param>
    /// <param name="occurredAtUtc">Явное время создания в UTC (источник — <see cref="TimeProvider"/> в Application).</param>
    /// <returns>Созданный агрегат <see cref="Product"/> либо доменная ошибка.</returns>
    public static Result<Product, DomainError> Create(
        ProductId id,
        ProductName name,
        string description,
        ProductPrice price,
        ProductCategory category,
        OwnerId ownerId,
        DateTimeOffset occurredAtUtc)
    {
        if (id.IsEmpty || ownerId.IsEmpty || description is null)
        {
            return Result.Failure<Product, DomainError>(ProductErrors.InvalidProduct());
        }

        if (occurredAtUtc == default)
        {
            return Result.Failure<Product, DomainError>(ProductErrors.InvalidTimestamp());
        }

        List<DomainError>? errors = null;
        if (name.Value is null || name.Value.Length is < ProductName.MinLength or > ProductName.MaxLength)
        {
            (errors ??= new List<DomainError>(3)).Add(ProductErrors.InvalidName());
        }

        if (category.Value is null ||
            category.Value.Length is < ProductCategory.MinLength or > ProductCategory.MaxLength)
        {
            (errors ??= new List<DomainError>(3)).Add(ProductErrors.InvalidCategory());
        }

        if (price.Value < 0m)
        {
            (errors ??= new List<DomainError>(3)).Add(ProductErrors.InvalidPrice());
        }

        if (errors is not null)
        {
            return Result.Failure<Product, DomainError>(DomainErrorList.Of(errors));
        }

        var initialSnapshot = new ProductState(
            id,
            name,
            description,
            price,
            category,
            ownerId,
            ProductStatus.Active,
            SearchRevision.Initial,
            occurredAtUtc);

        var product = new Product(id);
        var createdEvent = new ProductCreatedEvent(
            Guid.NewGuid(),
            id,
            ownerId,
            SearchRevision.Initial,
            initialSnapshot,
            occurredAtUtc);

        product.Raise(createdEvent, createdEvent.EventTypeInfo.PublishesToOutbox);
        return Result.Success<Product, DomainError>(product);
    }

    /// <summary>
    /// Создаёт новый активный товар из примитивных входных данных, агрегируя все ошибки валидации за один проход (0 аллокаций на успешном пути).
    /// </summary>
    /// <param name="id">Непустой идентификатор товара.</param>
    /// <param name="name">Название длиной от 3 до 100 символов.</param>
    /// <param name="description">Описание товара.</param>
    /// <param name="price">Неотрицательная цена в рублях.</param>
    /// <param name="category">Категория длиной от 3 до 100 символов.</param>
    /// <param name="ownerId">Непустой идентификатор владельца.</param>
    /// <param name="occurredAtUtc">Явное время создания в UTC.</param>
    /// <returns>Созданный агрегат <see cref="Product"/> либо доменная ошибка / список ошибок.</returns>
    public static Result<Product, DomainError> Create(
        Guid id,
        string name,
        string? description,
        decimal price,
        string category,
        Guid ownerId,
        DateTimeOffset occurredAtUtc)
    {
        if (id == Guid.Empty || ownerId == Guid.Empty || description is null)
        {
            return Result.Failure<Product, DomainError>(ProductErrors.InvalidProduct());
        }

        if (occurredAtUtc == default)
        {
            return Result.Failure<Product, DomainError>(ProductErrors.InvalidTimestamp());
        }

        var productId = ProductId.Create(id).Value;
        var owner = OwnerId.Create(ownerId).Value;

        List<DomainError>? errors = null;

        var nameResult = ProductName.Create(name);
        if (nameResult.IsFailure)
        {
            (errors ??= new List<DomainError>(3)).Add(nameResult.Error);
        }

        var categoryResult = ProductCategory.Create(category);
        if (categoryResult.IsFailure)
        {
            (errors ??= new List<DomainError>(3)).Add(categoryResult.Error);
        }

        var priceResult = ProductPrice.Create(price);
        if (priceResult.IsFailure)
        {
            (errors ??= new List<DomainError>(3)).Add(priceResult.Error);
        }

        if (errors is not null)
        {
            return Result.Failure<Product, DomainError>(DomainErrorList.Of(errors));
        }

        return Create(
            productId,
            nameResult.Value,
            description,
            priceResult.Value,
            categoryResult.Value,
            owner,
            occurredAtUtc);
    }

    /// <summary>
    /// Восстанавливает агрегат исключительно из упорядоченной истории событий без создания новых событий outbox и без аллокаций промежуточных снимков.
    /// </summary>
    /// <param name="history">Непустая последовательность сохранённых событий, начинающаяся с создания или импорта.</param>
    /// <returns>Восстановленный агрегат с подтверждённой версией и пустыми буферами изменений.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="history"/> равен <c>null</c>.</exception>
    /// <exception cref="InvalidDataException">История пуста, содержит дубликаты <c>EventId</c> или нарушает инварианты потока.</exception>
    public static Product FromHistory(IReadOnlyList<ProductDomainEvent> history)
    {
        ArgumentNullException.ThrowIfNull(history);

        if (history.Count == 0 || history[0] is null || history[0].ProductId.IsEmpty)
        {
            throw new InvalidDataException("Product history requires a valid initial event.");
        }

        var seenEventIds = new HashSet<Guid>(history.Count);
        for (var index = 0; index < history.Count; index++)
        {
            var currentEvent = history[index];
            if (currentEvent is null || currentEvent.EventId == Guid.Empty || !seenEventIds.Add(currentEvent.EventId))
            {
                throw new InvalidDataException("Product event identities must be non-empty and unique.");
            }
        }

        var product = new Product(history[0].ProductId);
        product.ReplayHistory(history);
        return product;
    }

    /// <summary>
    /// Возвращает неизменяемый снимок текущего состояния товара без очистки буферов событий.
    /// </summary>
    /// <returns>Экземпляр <see cref="ProductState"/>.</returns>
    public ProductState Snapshot()
    {
        return this.state.ToSnapshot();
    }

    /// <summary>
    /// Обновляет переданные атрибуты карточки товара, увеличивает поисковую ревизию и фиксирует событие обновления.
    /// </summary>
    /// <param name="occurredAtUtc">Явное время обновления в UTC.</param>
    /// <param name="name">Новое название либо <c>null</c> для сохранения прежнего.</param>
    /// <param name="description">Новое описание либо <c>null</c> для сохранения прежнего.</param>
    /// <param name="price">Новая цена в рублях либо <c>null</c> для сохранения прежней.</param>
    /// <param name="category">Новая категория либо <c>null</c> для сохранения прежней.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата остаётся неизменным.</returns>
    public UnitResult<DomainError> Update(
        DateTimeOffset occurredAtUtc,
        string? name = null,
        string? description = null,
        decimal? price = null,
        string? category = null)
    {
        if (occurredAtUtc == default)
        {
            return UnitResult.Failure(ProductErrors.InvalidTimestamp());
        }

        if (IsDeleted)
        {
            return UnitResult.Failure(ProductErrors.Deleted());
        }

        List<DomainError>? errors = null;

        var nextName = this.state.Name;
        if (name is not null)
        {
            var nameResult = ProductName.Create(name);
            if (nameResult.IsFailure)
            {
                (errors ??= new List<DomainError>(3)).Add(nameResult.Error);
            }
            else
            {
                nextName = nameResult.Value;
            }
        }

        var nextCategory = this.state.Category;
        if (category is not null)
        {
            var categoryResult = ProductCategory.Create(category);
            if (categoryResult.IsFailure)
            {
                (errors ??= new List<DomainError>(3)).Add(categoryResult.Error);
            }
            else
            {
                nextCategory = categoryResult.Value;
            }
        }

        var nextPrice = this.state.Price;
        if (price.HasValue)
        {
            var priceResult = ProductPrice.Create(price.Value);
            if (priceResult.IsFailure)
            {
                (errors ??= new List<DomainError>(3)).Add(priceResult.Error);
            }
            else
            {
                nextPrice = priceResult.Value;
            }
        }

        if (errors is not null)
        {
            return UnitResult.Failure(DomainErrorList.Of(errors));
        }

        return ApplyUpdate(
            occurredAtUtc,
            nextName,
            description ?? this.state.Description,
            nextPrice,
            nextCategory);
    }

    /// <summary>
    /// Обновляет переданные атрибуты карточки товара из уже проверенных объектов-значений.
    /// </summary>
    /// <param name="occurredAtUtc">Явное время обновления в UTC.</param>
    /// <param name="name">Новое название либо <c>null</c>.</param>
    /// <param name="description">Новое описание либо <c>null</c>.</param>
    /// <param name="price">Новая цена либо <c>null</c>.</param>
    /// <param name="category">Новая категория либо <c>null</c>.</param>
    /// <returns>Успех либо доменная ошибка.</returns>
    public UnitResult<DomainError> Update(
        DateTimeOffset occurredAtUtc,
        ProductName? name,
        string? description,
        ProductPrice? price,
        ProductCategory? category)
    {
        if (occurredAtUtc == default)
        {
            return UnitResult.Failure(ProductErrors.InvalidTimestamp());
        }

        if (IsDeleted)
        {
            return UnitResult.Failure(ProductErrors.Deleted());
        }

        return ApplyUpdate(
            occurredAtUtc,
            name ?? this.state.Name,
            description ?? this.state.Description,
            price ?? this.state.Price,
            category ?? this.state.Category);
    }

    /// <summary>
    /// Активирует неактивный товар, увеличивает поисковую ревизию и фиксирует событие активации.
    /// </summary>
    /// <param name="occurredAtUtc">Явное время активации в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата остаётся неизменным.</returns>
    public UnitResult<DomainError> Activate(DateTimeOffset occurredAtUtc)
    {
        if (occurredAtUtc == default)
        {
            return UnitResult.Failure(ProductErrors.InvalidTimestamp());
        }

        if (IsDeleted)
        {
            return UnitResult.Failure(ProductErrors.Deleted());
        }

        if (IsActive)
        {
            return UnitResult.Failure(ProductErrors.AlreadyActive());
        }

        var nextRevision = this.state.SearchRevision.Next();
        if (nextRevision.IsFailure)
        {
            return UnitResult.Failure(nextRevision.Error);
        }

        var nextSnapshot = (this.state with
        {
            Status = ProductStatus.Active,
            SearchRevision = nextRevision.Value
        }).ToSnapshot();

        var activatedEvent = new ProductActivatedEvent(
            Guid.NewGuid(),
            Id,
            OwnerId,
            nextRevision.Value,
            nextSnapshot,
            occurredAtUtc);

        Raise(activatedEvent, activatedEvent.EventTypeInfo.PublishesToOutbox);
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Деактивирует активный товар, увеличивает поисковую ревизию и фиксирует событие деактивации.
    /// </summary>
    /// <param name="occurredAtUtc">Явное время деактивации в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата остаётся неизменным.</returns>
    public UnitResult<DomainError> Deactivate(DateTimeOffset occurredAtUtc)
    {
        if (occurredAtUtc == default)
        {
            return UnitResult.Failure(ProductErrors.InvalidTimestamp());
        }

        if (IsDeleted)
        {
            return UnitResult.Failure(ProductErrors.Deleted());
        }

        if (!IsActive)
        {
            return UnitResult.Failure(ProductErrors.AlreadyDeactivated());
        }

        var nextRevision = this.state.SearchRevision.Next();
        if (nextRevision.IsFailure)
        {
            return UnitResult.Failure(nextRevision.Error);
        }

        var nextSnapshot = (this.state with
        {
            Status = ProductStatus.Inactive,
            SearchRevision = nextRevision.Value
        }).ToSnapshot();

        var deactivatedEvent = new ProductDeactivatedEvent(
            Guid.NewGuid(),
            Id,
            OwnerId,
            nextRevision.Value,
            nextSnapshot,
            occurredAtUtc);

        Raise(deactivatedEvent, deactivatedEvent.EventTypeInfo.PublishesToOutbox);
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Помечает товар терминально удалённым и фиксирует tombstone-событие без полей карточки.
    /// Повторный вызов на уже удалённом товаре идемпотентен и не создаёт новых событий.
    /// </summary>
    /// <param name="occurredAtUtc">Явное время удаления в UTC.</param>
    /// <returns>Успех либо ошибка переполнения ревизии / неинициализированного времени.</returns>
    public UnitResult<DomainError> MarkDeleted(DateTimeOffset occurredAtUtc)
    {
        if (occurredAtUtc == default)
        {
            return UnitResult.Failure(ProductErrors.InvalidTimestamp());
        }

        if (IsDeleted)
        {
            return UnitResult.Success<DomainError>();
        }

        var nextRevision = this.state.SearchRevision.Next();
        if (nextRevision.IsFailure)
        {
            return UnitResult.Failure(nextRevision.Error);
        }

        var deletedEvent = new ProductDeletedEvent(
            Guid.NewGuid(),
            Id,
            OwnerId,
            nextRevision.Value,
            occurredAtUtc);

        Raise(deletedEvent, deletedEvent.EventTypeInfo.PublishesToOutbox);
        return UnitResult.Success<DomainError>();
    }

    /// <inheritdoc/>
    protected override void Apply(ProductDomainEvent domainEvent)
    {
        this.state = ProductStateEvolver.Default.Evolve(in this.state, domainEvent, Version);
    }

    private UnitResult<DomainError> ApplyUpdate(
        DateTimeOffset occurredAtUtc,
        ProductName nextName,
        string nextDescription,
        ProductPrice nextPrice,
        ProductCategory nextCategory)
    {
        var nextRevision = this.state.SearchRevision.Next();
        if (nextRevision.IsFailure)
        {
            return UnitResult.Failure(nextRevision.Error);
        }

        var nextSnapshot = (this.state with
        {
            Name = nextName,
            Description = nextDescription,
            Price = nextPrice,
            Category = nextCategory,
            SearchRevision = nextRevision.Value
        }).ToSnapshot();

        var updatedEvent = new ProductUpdatedEvent(
            Guid.NewGuid(),
            Id,
            OwnerId,
            nextRevision.Value,
            nextSnapshot,
            occurredAtUtc);

        Raise(updatedEvent, updatedEvent.EventTypeInfo.PublishesToOutbox);
        return UnitResult.Success<DomainError>();
    }
}
