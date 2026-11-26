using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Domain.Services;

/// <summary>
/// Чистый доменный сервис переходов состояния товара (гибридный zero-alloc <c>Evolve</c>).
/// Для внутреннего replay в агрегате использует значимую структуру <see cref="ProductStateData"/> по readonly-ссылке (<c>in</c>),
/// исключая аллокации промежуточных <see cref="ProductState"/> в куче; для внешних потребителей и тестов предоставляет перегрузку над <see cref="ProductState"/>.
/// </summary>
public sealed class ProductStateEvolver
{
    /// <summary>
    /// Общий stateless-экземпляр сервиса переходов для использования из агрегата <c>Product</c>.
    /// </summary>
    public static readonly ProductStateEvolver Default = new();

    /// <summary>
    /// Вычисляет следующее состояние товара из текущего значения <see cref="ProductStateData"/> и доменного события без аллокаций в управляемой куче.
    /// </summary>
    /// <param name="current">Текущее состояние агрегата (игнорируется при <paramref name="currentVersion"/> равном <c>0</c>).</param>
    /// <param name="domainEvent">Очередное событие потока Event Sourcing.</param>
    /// <param name="currentVersion">Количество уже применённых событий потока до <paramref name="domainEvent"/>.</param>
    /// <returns>Новое неизменяемое значение <see cref="ProductStateData"/>.</returns>
    /// <exception cref="InvalidDataException">Событие нарушает идентичность, порядок ревизий, жизненный цикл или инварианты состояния.</exception>
    public ProductStateData Evolve(in ProductStateData current, ProductDomainEvent domainEvent, long currentVersion)
    {
        if (domainEvent is null
            || domainEvent.EventId == Guid.Empty
            || domainEvent.ProductId.IsEmpty
            || domainEvent.OwnerId.IsEmpty
            || domainEvent.OccurredOnUtc == default)
        {
            throw new InvalidDataException("Product event identity or timestamp is invalid.");
        }

        if (currentVersion < 0)
        {
            throw new InvalidDataException("Product stream version cannot be negative.");
        }

        if (currentVersion == 0)
        {
            return EvolveInitial(domainEvent);
        }

        if (current.IsDeleted || domainEvent.ProductId != current.Id || domainEvent.OwnerId != current.OwnerId)
        {
            throw new InvalidDataException("Product event identity or lifecycle is invalid.");
        }

        if (domainEvent.EventTypeInfo.IsInitial)
        {
            throw new InvalidDataException("Product stream cannot contain duplicate initial events.");
        }

        var expectedRevision = current.SearchRevision.Next();
        if (expectedRevision.IsFailure || domainEvent.SearchRevision != expectedRevision.Value)
        {
            throw new InvalidDataException("Product event search revision sequence is invalid.");
        }

        return domainEvent switch
        {
            ProductDeletedEvent deleted => current with
            {
                Status = ProductStatus.Deleted,
                SearchRevision = deleted.SearchRevision
            },
            ProductUpdatedEvent updated => EvolveUpdated(in current, updated),
            ProductActivatedEvent activated => EvolveActivityChange(in current, activated.State, ProductStatus.Active,
                activated.SearchRevision),
            ProductDeactivatedEvent deactivated => EvolveActivityChange(in current, deactivated.State,
                ProductStatus.Inactive, deactivated.SearchRevision),
            _ => throw new InvalidDataException($"Unsupported product domain event type '{domainEvent.EventType}'.")
        };
    }

    /// <summary>
    /// Чистая функциональная перегрузка <c>Evolve</c> над неизменяемым ссылочным снимком <see cref="ProductState"/>.
    /// Удобна для автономных проекций и юнит-тестов переходов без создания экземпляра агрегата.
    /// </summary>
    /// <param name="current">Текущий снимок состояния либо <c>null</c> для начального события потока.</param>
    /// <param name="domainEvent">Применяемое доменное событие.</param>
    /// <returns>Новый неизменяемый снимок <see cref="ProductState"/>.</returns>
    /// <exception cref="InvalidDataException">Событие нарушает правила перехода состояния.</exception>
    public ProductState Evolve(ProductState? current, ProductDomainEvent domainEvent)
    {
        if (current is null)
        {
            var initial = default(ProductStateData);
            return Evolve(in initial, domainEvent, currentVersion: 0).ToSnapshot();
        }

        var data = ProductStateData.FromSnapshot(current);
        return Evolve(in data, domainEvent, currentVersion: 1).ToSnapshot();
    }

    private static ProductStateData EvolveInitial(ProductDomainEvent domainEvent)
    {
        if (domainEvent.SearchRevision.Value < SearchRevision.MinValue)
        {
            throw new InvalidDataException("Initial product event must have a positive search revision.");
        }

        switch (domainEvent)
        {
            case ProductCreatedEvent created:
                if (created.SearchRevision != SearchRevision.Initial)
                {
                    throw new InvalidDataException("Product creation event must have initial search revision 1.");
                }

                ValidateSnapshot(created.State, created);
                if (created.State.Status != ProductStatus.Active)
                {
                    throw new InvalidDataException("A product must be active when created.");
                }

                return ProductStateData.FromSnapshot(created.State);

            case ProductImportedEvent imported:
                ValidateSnapshot(imported.State, imported);
                if (imported.State.Status is not (ProductStatus.Active or ProductStatus.Inactive))
                {
                    throw new InvalidDataException("Imported product baseline cannot be in deleted status.");
                }

                return ProductStateData.FromSnapshot(imported.State);

            default:
                throw new InvalidDataException("Product history must begin with creation or import.");
        }
    }

    private static ProductStateData EvolveUpdated(in ProductStateData current, ProductUpdatedEvent updated)
    {
        ValidateSnapshot(updated.State, updated);
        if (updated.State.CreatedAtUtc != current.CreatedAtUtc)
        {
            throw new InvalidDataException("A product update cannot modify creation timestamp.");
        }

        if (updated.State.Status != current.Status)
        {
            throw new InvalidDataException("A product update cannot change activity status.");
        }

        return ProductStateData.FromSnapshot(updated.State);
    }

    private static ProductStateData EvolveActivityChange(
        in ProductStateData current,
        ProductState nextState,
        ProductStatus targetStatus,
        SearchRevision nextRevision)
    {
        if (nextState is null)
        {
            throw new InvalidDataException("Product activity event requires a state snapshot.");
        }

        if (current.Status == targetStatus)
        {
            throw new InvalidDataException("Product activity event has an invalid transition.");
        }

        var expected = current with
        {
            Status = targetStatus,
            SearchRevision = nextRevision
        };

        var actual = ProductStateData.FromSnapshot(nextState);
        if (actual != expected)
        {
            throw new InvalidDataException("Product activity event snapshot diverges from expected state.");
        }

        return expected;
    }

    private static void ValidateSnapshot(ProductState? state, ProductDomainEvent domainEvent)
    {
        if (state is null
            || state.Id != domainEvent.ProductId
            || state.OwnerId != domainEvent.OwnerId
            || state.SearchRevision != domainEvent.SearchRevision
            || state.Description is null
            || state.CreatedAtUtc == default
            || !Enum.IsDefined(state.Status)
            || state.Name.Value is null
            || state.Name.Value.Length is < ProductName.MinLength or > ProductName.MaxLength
            || state.Category.Value is null
            || state.Category.Value.Length is < ProductCategory.MinLength or > ProductCategory.MaxLength
            || state.Price.Value < 0m)
        {
            throw new InvalidDataException("Product event state is invalid.");
        }
    }
}
