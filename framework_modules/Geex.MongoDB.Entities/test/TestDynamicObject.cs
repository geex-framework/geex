using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using Shouldly;

namespace MongoDB.Entities.Tests
{
    [TestClass]
    public class TestDynamicObject
    {
        [TestMethod]
        public async Task create_json_object_should_work()
        {
            var dbContext = new DbContext();
            await dbContext.DeleteTypedAsync<TableData>();
            dbContext.Dispose();
            dbContext = new DbContext();
            var tempName = ObjectId.GenerateNewId().ToString();
            var data = new TableData()
            {
                DataType = "object",
                Data = new JsonObject { { "customerType", "VIP" }, { "customerName", tempName }, { "test", new JsonObject { { "key", "value" } } } }
            };
            dbContext.Attach(data);
            var data2 = new TableData()
            {
                DataType = "array",
                Data = new JsonArray(new JsonObject { { "customerType", "VIP" }, { "customerName", tempName }, { "test", new JsonObject { { "key", "value" } } } }, new JsonArray(new JsonObject { { "customerType", "test" }, { "customerName", tempName }, { "test", new JsonObject { { "key", "value" } } } }))
            };
            dbContext.Attach(data2);
            var dataNull = new TableData()
            {
                DataType = "null",
                Data = null
            };
            dbContext.Attach(dataNull);
            var dataSimple = new TableData()
            {
                DataType = "simple",
                Data = "test"
            };
            dbContext.Attach(dataSimple);
            await dbContext.SaveChanges();
            dbContext.Dispose();
            dbContext = new DbContext();
            var item = dbContext.Query<TableData>().ToList();
            item.Count.ShouldBe(4);
            var objectData = item.First(x => x.DataType == "object");
            objectData.Data["customerType"].GetValue<string>().ShouldBe("VIP");
            objectData.Data.ShouldBeOfType<JsonObject>();
            var arrayData = item.First(x => x.DataType == "array");
            arrayData.Data.ShouldBeOfType<JsonArray>();
            arrayData.Data[1].ShouldBeOfType<JsonArray>();
            arrayData.Data[1][0]["customerType"].GetValue<string>().ShouldBe("test");
            var nullData = item.First(x => x.DataType == "null");
            nullData.Data.ShouldBeNull();
            var simpleData = item.First(x => x.DataType == "simple");
            simpleData.Data.GetValue<string>().ShouldBe("test");

        }

        [TestMethod]
        public async Task json_object_should_response_in_correct_format()
        {
            var dbContext = new DbContext();
            await dbContext.DeleteTypedAsync<TableData>();
            dbContext.Dispose();
            dbContext = new DbContext();
            var tempName = ObjectId.GenerateNewId().ToString();
            var now = DateTime.Now;
            var data = new TableData()
            {
                DataType = "object",
                Data = new JsonObject { { "int", 1 }, { "decimal", 1m }, { "datetime", now }, { "bool", true } }
            };
            dbContext.Attach(data);
            await dbContext.SaveChanges();
            dbContext.Dispose();
            dbContext = new DbContext();
            var item = dbContext.Query<TableData>().ToList();
            var objectData = item.First(x => x.DataType == "object");
            objectData.Data["int"].GetValue<int>().ShouldBe(1);
            objectData.Data["decimal"].GetValue<decimal>().ShouldBe(1m);
            objectData.Data["datetime"].GetValue<DateTime>().ShouldBe(now);
            objectData.Data["bool"].GetValue<bool>().ShouldBe(true);
            objectData.Data.ShouldBeOfType<JsonObject>();
        }


        [TestMethod]
        public async Task query_dynamic_object_should_match_only_the_requested_json_field()
        {
            var vip = new TableData { Data = new JsonObject { ["customerType"] = "VIP" } };
            var regular = new TableData { Data = new JsonObject { ["customerType"] = "regular", ["name"] = "VIP" } };
            using (var write = new DbContext())
            {
                await write.DeleteTypedAsync<TableData>();
                write.Attach(vip);
                write.Attach(regular);
                await write.SaveChanges();
            }

            using var read = new DbContext();
            var matches = await read.Find<TableData>()
                .MatchExpression("{ $eq: ['$Data.customerType', 'VIP'] }")
                .ExecuteAsync();

            matches.Single().Id.ShouldBe(vip.Id);
        }
    }

    public class TableData : EntityBase<TableData>
    {
        public string DataType { get; set; }
        public JsonNode Data { get; set; }
    }
}
