using CatalogService.Domain.Entities;
using CatalogService.Infrastructure.Persistence;
using CatalogService.Infrastructure.Persistence.Repositories;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Xunit;

namespace CatalogService.UnitTests.Persistence;

public class OutboxRepositoryTests
{
    // Documents from before the two date fields do not have them; MongoDB matches those only with null.
    [Fact]
    public async Task GetUnprocessed_Filter_MatchesMissingFieldsAndDueMessages()
    {
        BsonMappingConfiguration.Configure();
        FilterDefinition<OutboxMessage>? filter = null;
        var collection = new Mock<IMongoCollection<OutboxMessage>>();
        collection
            .Setup(c => c.FindAsync(
                It.IsAny<FilterDefinition<OutboxMessage>>(),
                It.IsAny<FindOptions<OutboxMessage, OutboxMessage>>(),
                It.IsAny<CancellationToken>()))
            .Callback((FilterDefinition<OutboxMessage> f, FindOptions<OutboxMessage, OutboxMessage> _, CancellationToken _) =>
                filter = f)
            .ReturnsAsync(Mock.Of<IAsyncCursor<OutboxMessage>>());
        var database = new Mock<IMongoDatabase>();
        database
            .Setup(d => d.GetCollection<OutboxMessage>("outbox_messages", null))
            .Returns(collection.Object);

        await new OutboxRepository(new CatalogDbContext(database.Object)).GetUnprocessedAsync();

        var rendered = filter!.Render(new RenderArgs<OutboxMessage>(
            BsonSerializer.LookupSerializer<OutboxMessage>(), BsonSerializer.SerializerRegistry));
        var due = rendered["$or"][1]["nextAttemptAt"]["$lte"].ToUniversalTime();
        Assert.InRange(due, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow);
        Assert.Equal(
            new BsonDocument
            {
                { "processedAt", BsonNull.Value },
                { "deadLetteredAt", BsonNull.Value },
                {
                    "$or", new BsonArray
                    {
                        new BsonDocument("nextAttemptAt", BsonNull.Value),
                        new BsonDocument("nextAttemptAt", new BsonDocument("$lte", due))
                    }
                }
            },
            rendered);
    }
}
