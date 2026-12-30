using CatalogService.Application.Interfaces;
using CatalogService.Domain.Entities;
using MongoDB.Driver;

namespace CatalogService.Infrastructure.Persistence.Repositories;

public class OutboxRepository : IOutboxRepository
{
    private readonly CatalogDbContext _context;

    public OutboxRepository(CatalogDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        await _context.OutboxMessages.InsertOneAsync(message, cancellationToken: cancellationToken);
    }

    public async Task<List<OutboxMessage>> GetUnprocessedAsync(int batchSize = 50, CancellationToken cancellationToken = default)
    {
        // Older documents have no NextAttemptAt or DeadLetteredAt; comparing with null matches them too.
        var filter = Builders<OutboxMessage>.Filter.And(
            Builders<OutboxMessage>.Filter.Eq(m => m.ProcessedAt, null),
            Builders<OutboxMessage>.Filter.Eq(m => m.DeadLetteredAt, null),
            Builders<OutboxMessage>.Filter.Or(
                Builders<OutboxMessage>.Filter.Eq(m => m.NextAttemptAt, null),
                Builders<OutboxMessage>.Filter.Lte(m => m.NextAttemptAt, DateTime.UtcNow))
        );

        return await _context.OutboxMessages
            .Find(filter)
            .SortBy(m => m.CreatedAt)
            .Limit(batchSize)
            .ToListAsync(cancellationToken);
    }

    public async Task MarkAsProcessedAsync(string id, CancellationToken cancellationToken = default)
    {
        var filter = Builders<OutboxMessage>.Filter.Eq(m => m.Id, id);
        var update = Builders<OutboxMessage>.Update.Set(m => m.ProcessedAt, DateTime.UtcNow);

        await _context.OutboxMessages.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
    }

    public async Task IncrementRetryAsync(string id, string errorMessage, DateTime nextAttemptAt, CancellationToken cancellationToken = default)
    {
        var filter = Builders<OutboxMessage>.Filter.Eq(m => m.Id, id);
        var update = Builders<OutboxMessage>.Update
            .Inc(m => m.RetryCount, 1)
            .Set(m => m.ErrorMessage, errorMessage)
            .Set(m => m.NextAttemptAt, nextAttemptAt);

        await _context.OutboxMessages.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
    }

    public async Task MarkAsDeadLetterAsync(string id, string errorMessage, CancellationToken cancellationToken = default)
    {
        var filter = Builders<OutboxMessage>.Filter.Eq(m => m.Id, id);
        var update = Builders<OutboxMessage>.Update
            .Inc(m => m.RetryCount, 1)
            .Set(m => m.ErrorMessage, errorMessage)
            .Set(m => m.DeadLetteredAt, DateTime.UtcNow);

        await _context.OutboxMessages.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
    }
}
