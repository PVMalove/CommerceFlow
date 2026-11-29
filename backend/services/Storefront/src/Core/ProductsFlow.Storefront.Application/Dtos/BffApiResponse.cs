namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Универсальный публичный JSON-конверт успешного ответа BFF (<c>{"data": ..., "meta": ...}</c>).
/// </summary>
/// <typeparam name="TData">Тип поля <c>data</c>.</typeparam>
/// <typeparam name="TMeta">Тип поля <c>meta</c>.</typeparam>
/// <param name="Data">Полезная нагрузка ответа.</param>
/// <param name="Meta">Метаданные ответа (пустой объект <c>{}</c> либо курсор/статус обогащения).</param>
public sealed record BffApiResponse<TData, TMeta>(TData Data, TMeta Meta);
