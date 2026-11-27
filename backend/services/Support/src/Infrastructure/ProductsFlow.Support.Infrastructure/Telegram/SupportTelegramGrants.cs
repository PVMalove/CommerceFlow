using ProductsFlow.Support.Application.Telegram;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Buffers.Text;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Support.Infrastructure.Persistence;

namespace ProductsFlow.Support.Infrastructure.Telegram;

internal sealed class SupportTelegramGrants : ISupportTelegramGrants
{
    private readonly SupportDbContext database;
    private readonly TimeProvider clock;

    public SupportTelegramGrants(SupportDbContext database, TimeProvider clock)
    {
        this.database = database;
        this.clock = clock;
    }

    public async Task<string?> IssueAsync(Guid authorId, CancellationToken cancellationToken)
    {
        await using var transaction = await this.database.Database.BeginTransactionAsync(IsolationLevel.Serializable,
            cancellationToken);
        if (await this.database.DeletedUsers.AnyAsync(row => row.Id == authorId, cancellationToken))
        {
            return null;
        }

        var now = this.clock.GetUtcNow();
        await this.database.TelegramGrants.Where(grant => grant.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);

        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));
        this.database.TelegramGrants.Add(new TelegramGrantRow
        {
            AuthorId = authorId,
            CodeHash = Hash(code),
            ExpiresAt = now.AddMinutes(15)
        });
        await this.database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return code;
    }

    public async Task<bool> LinkAsync(long chatId, string code, CancellationToken cancellationToken)
    {
        if (code.Length != 32)
        {
            return false;
        }

        var now = this.clock.GetUtcNow();
        var hash = Hash(code);
        var existing = await this.database.TelegramGrants.AsNoTracking().SingleOrDefaultAsync(
            grant => grant.ChatId == chatId && grant.ExpiresAt > now, cancellationToken);
        if (existing is not null)
        {
            return existing.CodeHash == hash;
        }

        await this.database.TelegramGrants.Where(grant => grant.ChatId == chatId && grant.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
        return await this.database.TelegramGrants
            .Where(grant => grant.CodeHash == hash && grant.ExpiresAt > now && grant.ChatId == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(grant => grant.ChatId, chatId), cancellationToken) == 1;
    }

    public Task<Guid?> ReadAuthorAsync(long chatId, CancellationToken cancellationToken)
    {
        var now = this.clock.GetUtcNow();
        return this.database.TelegramGrants.AsNoTracking()
            .Where(grant => grant.ChatId == chatId && grant.ExpiresAt > now)
            .Select(grant => (Guid?)grant.AuthorId).SingleOrDefaultAsync(cancellationToken);
    }

    private static string Hash(string code)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
    }
}
