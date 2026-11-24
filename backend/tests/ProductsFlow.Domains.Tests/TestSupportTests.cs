using ProductsFlow.TestSupport;
using ProductsFlow.TestSupport.Fakes;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: TestSupport.
/// </summary>
public class TestSupportTests
{
    /// <summary>
    /// Проверяет отмену тестовой транзакции при освобождении без фиксации.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task FakeUnitOfWorkRollsBackUnlessCommittedAsync()
    {
        var abandoned = new FakeUnitOfWork();
        await abandoned.DisposeAsync();
        Assert.True(abandoned.RolledBack);
        var committed = new FakeUnitOfWork();
        await committed.CommitAsync();
        await committed.DisposeAsync();
        Assert.False(committed.RolledBack);
        await committed.RollbackAsync();
        Assert.False(committed.Committed);
    }
}
