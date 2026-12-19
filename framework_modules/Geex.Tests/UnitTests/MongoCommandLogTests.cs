using System.Text.Json;
using MongoDB.Bson;

namespace Geex.Tests.UnitTests;

public sealed class MongoCommandLogTests
{
    [Fact]
    public void CommandIncludesNestedBusinessParameters()
    {
        var command = new BsonDocument
        {
            { "find", "orders" },
            { "filter", new BsonDocument
                {
                    { "active", true },
                    { "amount", new BsonDocument("$gte", new BsonDecimal128(12.50m)) },
                    { "status", new BsonDocument("$in", new BsonArray { "Pending", "Paid" }) }
                }
            },
            { "limit", 10 }
        };

        using var log = JsonDocument.Parse(command.ToLogJson());

        Assert.Equal("orders", log.RootElement.GetProperty("find").GetString());
        Assert.Equal(10, log.RootElement.GetProperty("limit").GetInt32());
        Assert.Equal(command, BsonDocument.Parse(log.RootElement.GetRawText()));
    }

    [Fact]
    public void ReplyPreservesReturnedDocumentsAndBsonTypes()
    {
        var first = new BsonDocument
        {
            { "_id", ObjectId.Parse("6566350365032250e0e78433") },
            { "createdAt", new BsonDateTime(1735689600000L) },
            { "name", "订单 A" },
            { "note", BsonNull.Value }
        };
        var second = new BsonDocument("attachment", new BsonBinaryData(new byte[] { 0, 127, 255 }));
        var reply = new BsonDocument("cursor", new BsonDocument("firstBatch", new BsonArray { first, second }));

        using var log = JsonDocument.Parse(reply.ToLogJson());

        var batch = log.RootElement.GetProperty("cursor").GetProperty("firstBatch");
        Assert.Equal(2, batch.GetArrayLength());
        Assert.Equal(first, BsonDocument.Parse(batch[0].GetRawText()));
        Assert.Equal(second, BsonDocument.Parse(batch[1].GetRawText()));
    }
}
