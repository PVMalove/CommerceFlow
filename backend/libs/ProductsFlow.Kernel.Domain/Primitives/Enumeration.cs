using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace ProductsFlow.Kernel.Domain.Primitives;

/// <summary>
/// Базовый класс для типобезопасных перечислений с поведением (Smart Enum).
/// Кэширует элементы каждого наследника один раз через <see cref="FrozenDictionary{TKey,TValue}"/>,
/// исключая повторную рефлексию и лишние аллокации при поиске в рантайме.
/// </summary>
public abstract class Enumeration : IEquatable<Enumeration>, IComparable<Enumeration>, IComparable
{
    /// <summary>
    /// Инициализирует элемент перечисления устойчивыми идентификатором и строковым именем.
    /// </summary>
    /// <param name="id">Уникальный числовой идентификатор элемента.</param>
    /// <param name="name">Стабильное строковое имя элемента.</param>
    protected Enumeration(int id, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Id = id;
        Name = name;
    }

    /// <summary>
    /// Уникальный числовой идентификатор элемента перечисления.
    /// </summary>
    public int Id
    {
        get;
    }

    /// <summary>
    /// Устойчивое строковое имя элемента перечисления.
    /// </summary>
    public string Name
    {
        get;
    }

    /// <summary>
    /// Возвращает все объявленные статические элементы указанного типа перечисления.
    /// </summary>
    /// <typeparam name="TEnumeration">Конкретный тип наследника <see cref="Enumeration"/>.</typeparam>
    /// <returns>Неизменяемый массив всех элементов перечисления.</returns>
    public static IReadOnlyList<TEnumeration> GetAll<TEnumeration>()
        where TEnumeration : Enumeration
    {
        return EnumerationCache<TEnumeration>.All;
    }

    /// <summary>
    /// Выполняет поиск элемента по числовому идентификатору без выброса исключений и без рефлексии.
    /// </summary>
    /// <typeparam name="TEnumeration">Конкретный тип наследника <see cref="Enumeration"/>.</typeparam>
    /// <param name="id">Числовой идентификатор элемента.</param>
    /// <param name="value">Найденный элемент либо <c>null</c>.</param>
    /// <returns><c>true</c>, если элемент найден; иначе <c>false</c>.</returns>
    public static bool TryFromId<TEnumeration>(int id, [NotNullWhen(true)] out TEnumeration? value)
        where TEnumeration : Enumeration
    {
        return EnumerationCache<TEnumeration>.ById.TryGetValue(id, out value);
    }

    /// <summary>
    /// Выполняет поиск элемента по стабильному строковому имени (без учёта регистра или строго согласно кэшу) без рефлексии.
    /// </summary>
    /// <typeparam name="TEnumeration">Конкретный тип наследника <see cref="Enumeration"/>.</typeparam>
    /// <param name="name">Строковое имя элемента.</param>
    /// <param name="value">Найденный элемент либо <c>null</c>.</param>
    /// <returns><c>true</c>, если элемент найден; иначе <c>false</c>.</returns>
    public static bool TryFromName<TEnumeration>(string? name, [NotNullWhen(true)] out TEnumeration? value)
        where TEnumeration : Enumeration
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            value = null;
            return false;
        }

        return EnumerationCache<TEnumeration>.ByName.TryGetValue(name, out value);
    }

    /// <summary>
    /// Вычисляет абсолютную разницу между числовыми идентификаторами двух элементов.
    /// </summary>
    /// <param name="firstValue">Первый элемент.</param>
    /// <param name="secondValue">Второй элемент.</param>
    /// <returns>Неотрицательная разница их <see cref="Id"/>.</returns>
    public static int AbsoluteDifference(Enumeration firstValue, Enumeration secondValue)
    {
        ArgumentNullException.ThrowIfNull(firstValue);
        ArgumentNullException.ThrowIfNull(secondValue);
        return Math.Abs(firstValue.Id - secondValue.Id);
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Name;
    }

    /// <inheritdoc/>
    public bool Equals(Enumeration? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return GetType() == other.GetType() && Id == other.Id;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
    {
        return obj is Enumeration other && Equals(other);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return HashCode.Combine(GetType(), Id);
    }

    /// <inheritdoc/>
    public int CompareTo(Enumeration? other)
    {
        if (other is null)
        {
            return 1;
        }

        return Id.CompareTo(other.Id);
    }

    /// <inheritdoc/>
    public int CompareTo(object? obj)
    {
        return obj is Enumeration other ? CompareTo(other) : 1;
    }

    /// <summary>
    /// Проверяет равенство двух элементов перечисления.
    /// </summary>
    /// <param name="left">Левый операнд.</param>
    /// <param name="right">Правый операнд.</param>
    /// <returns><c>true</c>, если элементы равны; иначе <c>false</c>.</returns>
    public static bool operator ==(Enumeration? left, Enumeration? right)
    {
        return Equals(left, right);
    }

    /// <summary>
    /// Проверяет неравенство двух элементов перечисления.
    /// </summary>
    /// <param name="left">Левый операнд.</param>
    /// <param name="right">Правый операнд.</param>
    /// <returns><c>true</c>, если элементы не равны; иначе <c>false</c>.</returns>
    public static bool operator !=(Enumeration? left, Enumeration? right)
    {
        return !Equals(left, right);
    }

    private static class EnumerationCache<TEnumeration>
        where TEnumeration : Enumeration
    {
        internal static readonly ImmutableArray<TEnumeration> All;
        internal static readonly FrozenDictionary<int, TEnumeration> ById;
        internal static readonly FrozenDictionary<string, TEnumeration> ByName;

        static EnumerationCache()
        {
            var items = typeof(TEnumeration)
                .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(field => field.FieldType == typeof(TEnumeration))
                .Select(field => (TEnumeration)field.GetValue(null)!)
                .ToImmutableArray();

            All = items;
            ById = items.ToFrozenDictionary(item => item.Id);
            ByName = items.ToFrozenDictionary(item => item.Name, StringComparer.Ordinal);
        }
    }
}
