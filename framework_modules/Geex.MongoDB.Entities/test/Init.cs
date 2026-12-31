using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using System.Threading.Tasks;

namespace MongoDB.Entities.Tests
{
    [TestClass]
    public static class InitTest
    {
        [AssemblyInitialize]
        public static async Task Init(TestContext _)
        {
            var connection = Environment.GetEnvironmentVariable("GEEX_ORM_TEST_MONGO");
            if (connection == null)
            {
                await DB.InitAsync("mongodb-entities-test");
                return;
            }

            var url = MongoUrl.Create(connection);
            var settings = MongoClientSettings.FromUrl(url);
            settings.LinqProvider = LinqProvider.V2;
            await DB.InitAsync(url.DatabaseName, settings);
        }
    }
}
