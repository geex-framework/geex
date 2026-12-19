using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;

namespace Geex
{
    public static class MongoDB_Bson_Extensions
    {
        private static readonly JsonWriterSettings LogSettings = new() { OutputMode = JsonOutputMode.RelaxedExtendedJson };

        internal static string ToLogJson(this BsonDocument document) => BsonExtensionMethods.ToJson(document, LogSettings);

        public static IEnumerable<BsonClassMap> GetRegisteredClassMaps<T>(this BsonClassMap<T> bsonClassMap) => BsonClassMap.GetRegisteredClassMaps();
    }
}
