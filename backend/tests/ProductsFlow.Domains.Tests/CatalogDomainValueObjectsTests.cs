using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Services;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Primitives;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверяет Value Objects, Smart Enums (<see cref="Enumeration"/>), сущности <c>Entity&lt;TId&gt;</c>,
/// чистый <see cref="ProductStateEvolver"/> и обязательность явной метки времени в Domain-слое Catalog.
/// </summary>
public sealed class CatalogDomainValueObjectsTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-22T10:00:00Z");

    /// <summary>
    /// Проверяет кэшированный поиск Smart Enum (<see cref="Enumeration"/>) по имени, ID и списку всех значений.
    /// </summary>
    [Fact]
    public void SmartEnumsSupportCachedLookupAndMetadata()
    {
        Assert.Equal(6, Enumeration.GetAll<ProductEventType>().Count);
        Assert.True(Enumeration.TryFromName<ProductEventType>("product.created.v2", out var created));
        Assert.Equal(ProductEventType.Created, created);
        Assert.True(created.IsInitial);
        Assert.False(created.IsTerminal);
        Assert.True(created.PublishesToOutbox);

        Assert.True(Enumeration.TryFromId<ProductEventType>(2, out var imported));
        Assert.Equal(ProductEventType.Imported, imported);
        Assert.False(imported.PublishesToOutbox);

        Assert.False(Enumeration.TryFromName<ProductEventType>("product.unknown.v99", out _));
        Assert.Equal("created", ProductAuditAction.Created.ToActionName());
        Assert.Equal("image_updated", ProductAuditAction.ImageUpdated.ToActionName());
        Assert.Equal("image_deleted", ProductAuditAction.ImageDeleted.ToActionName());
        Assert.Equal(7, Enum.GetValues<ProductAuditAction>().Length);
    }

    /// <summary>
    /// Проверяет белый список MIME-типов изображений и лимит размера файла.
    /// </summary>
    [Fact]
    public void ImageValueObjectsEnforceWhitelistAndSizeLimits()
    {
        var jpeg = ImageContentType.Create("  IMAGE/JPEG ");
        Assert.True(jpeg.IsSuccess);
        Assert.Equal(ImageContentType.Jpeg, jpeg.Value);
        Assert.Equal(".jpg", jpeg.Value.FileExtension);

        Assert.Equal("unsupported_image_content_type", ImageContentType.Create("image/gif").Error.Code);
        Assert.Equal("unsupported_image_content_type", ImageContentType.Create(null).Error.Code);

        Assert.True(ImageSizeBytes.Create(1).IsSuccess);
        Assert.True(ImageSizeBytes.Create(ImageSizeBytes.MaxBytes).IsSuccess);
        Assert.Equal("invalid_image_size", ImageSizeBytes.Create(0).Error.Code);
        Assert.Equal("invalid_image_size", ImageSizeBytes.Create(ImageSizeBytes.MaxBytes + 1).Error.Code);
    }

    /// <summary>
    /// Проверяет точный перевод цены <see cref="ProductPrice"/> в копейки по правилу <c>ROUND_HALF_UP</c>.
    /// </summary>
    /// <param name="rubles">Цена в рублях.</param>
    /// <param name="expectedKopecks">Ожидаемая сумма в копейках.</param>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1.005, 101)]
    [InlineData(2.675, 268)]
    [InlineData(19.99, 1999)]
    public void ProductPriceConvertsToKopecksUsingHalfUpRounding(decimal rubles, long expectedKopecks)
    {
        var price = ProductPrice.Create(rubles).Value;
        Assert.Equal(expectedKopecks, price.ToKopecks().Value);
    }

    /// <summary>
    /// Проверяет защиту <see cref="SearchRevision"/> от неположительных значений и переполнения <see cref="int.MaxValue"/>.
    /// </summary>
    [Fact]
    public void SearchRevisionValidatesBoundsAndOverflow()
    {
        Assert.Equal("invalid_search_revision", SearchRevision.Create(0).Error.Code);
        Assert.Equal("invalid_search_revision", SearchRevision.Create(-5).Error.Code);

        var next = SearchRevision.Initial.Next();
        Assert.True(next.IsSuccess);
        Assert.Equal(2, next.Value.Value);

        var max = SearchRevision.Create(int.MaxValue).Value;
        Assert.Equal("search_revision_overflow", max.Next().Error.Code);
    }

    /// <summary>
    /// Проверяет семантику идентичности <see cref="CSharpFunctionalExtensions.Entity{TId}"/> для <see cref="ProductImage"/> и <see cref="Product"/>.
    /// </summary>
    [Fact]
    public void EntitiesCompareByTypedIdentifier()
    {
        var productId = ProductId.NewId();
        var size = ImageSizeBytes.Create(1024).Value;

        var first = ProductImage.Create(productId, "key-1", ImageContentType.Png, size, BaseTime, BaseTime).Value;
        var second = ProductImage
            .Create(productId, "key-2", ImageContentType.Webp, size, BaseTime, BaseTime.AddMinutes(1)).Value;

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());

        var invalidRange = ProductImage.Create(productId, "key-1", ImageContentType.Png, size, BaseTime,
            BaseTime.AddSeconds(-1));
        Assert.Equal("invalid_timestamp", invalidRange.Error.Code);
    }

    /// <summary>
    /// Проверяет чистую функцию <see cref="ProductStateEvolver.Evolve(Catalog.Domain.Snapshots.ProductState?, ProductDomainEvent)"/> без создания агрегата.
    /// </summary>
    [Fact]
    public void PureStateEvolverComputesTransitionsDeterministically()
    {
        var evolver = new ProductStateEvolver();
        var product = Product
            .Create(Guid.NewGuid(), "Keyboard", "Mechanical", 150m, "Hardware", Guid.NewGuid(), BaseTime).Value;
        Assert.True(product.Update(BaseTime.AddMinutes(1), price: 175m).IsSuccess);
        Assert.True(product.Deactivate(BaseTime.AddMinutes(2)).IsSuccess);
        Assert.True(product.MarkDeleted(BaseTime.AddMinutes(3)).IsSuccess);

        var s1 = evolver.Evolve(null, product.Changes[0]);
        Assert.Equal(ProductStatus.Active, s1.Status);
        Assert.Equal(150m, s1.Price.Value);

        var s2 = evolver.Evolve(s1, product.Changes[1]);
        Assert.Equal(175m, s2.Price.Value);
        Assert.Equal(2, s2.SearchRevision.Value);

        var s3 = evolver.Evolve(s2, product.Changes[2]);
        Assert.Equal(ProductStatus.Inactive, s3.Status);
        Assert.Equal(3, s3.SearchRevision.Value);

        var s4 = evolver.Evolve(s3, product.Changes[3]);
        Assert.Equal(ProductStatus.Deleted, s4.Status);
        Assert.Equal(4, s4.SearchRevision.Value);
        Assert.Equal(product.Snapshot(), s4);
    }

    /// <summary>
    /// Проверяет обязательность явной метки времени: передача <c>default(DateTimeOffset)</c> отклоняется на всех операциях агрегата.
    /// </summary>
    [Fact]
    public void DefaultTimestampIsRejectedAcrossAggregateOperations()
    {
        var failedCreate = Product.Create(Guid.NewGuid(), "Mouse", "", 50m, "Hardware", Guid.NewGuid(), default);
        Assert.Equal("invalid_timestamp", failedCreate.Error.Code);

        var product = Product.Create(Guid.NewGuid(), "Mouse", "", 50m, "Hardware", Guid.NewGuid(), BaseTime).Value;
        Assert.Equal("invalid_timestamp", product.Update(default, name: "Mouse Pro").Error.Code);
        Assert.Equal("invalid_timestamp", product.Deactivate(default).Error.Code);
        Assert.Equal("invalid_timestamp", product.MarkDeleted(default).Error.Code);

        Assert.True(product.Deactivate(BaseTime.AddMinutes(1)).IsSuccess);
        Assert.Equal("invalid_timestamp", product.Activate(default).Error.Code);
    }

    /// <summary>
    /// Проверяет полную матрицу политики видимости <see cref="ProductVisibilityPolicy.IsVisibleInCatalog(Product, Viewer, bool)"/>.
    /// </summary>
    [Fact]
    public void VisibilityPolicyHandlesOwnerAdminAndOwnerActivity()
    {
        var policy = new ProductVisibilityPolicy();
        var owner = OwnerId.Create(Guid.NewGuid()).Value;
        var stranger = OwnerId.Create(Guid.NewGuid()).Value;
        var product = Product.Create(Guid.NewGuid(), "Monitor", "", 300m, "Displays", owner.Value, BaseTime).Value;

        Assert.True(policy.IsVisibleInCatalog(product, Viewer.Anonymous, ownerIsActive: true));
        Assert.False(policy.IsVisibleInCatalog(product, Viewer.Anonymous, ownerIsActive: false));
        Assert.True(policy.IsVisibleInCatalog(product, new Viewer(owner, false), ownerIsActive: false));
        Assert.True(policy.IsVisibleInCatalog(product, new Viewer(stranger, IsAdmin: true), ownerIsActive: false));

        Assert.True(product.MarkDeleted(BaseTime.AddMinutes(1)).IsSuccess);
        Assert.False(policy.IsVisibleInCatalog(product, new Viewer(owner, false), ownerIsActive: true));
        Assert.False(policy.IsVisibleInCatalog(product, new Viewer(stranger, IsAdmin: true), ownerIsActive: true));
    }
}
