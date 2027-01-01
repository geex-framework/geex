using Geex.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Entities;
using MongoDB.Bson.Serialization;
using MongoDB.Entities.Utilities;

namespace MongoDB.Entities.Tests;

[TestClass]
public class TestClassMapLifecycle
{
    [TestMethod]
    public void Frozen_class_map_can_be_revisited_without_mutating_root_metadata()
    {
        var map = new BsonClassMap<FrozenEntity>();
        map.AutoMap();
        Assert.IsTrue(BsonClassMap.TryRegisterClassMap(map));
        _ = new FrozenEntity { Id = ObjectId.GenerateNewId().ToString() }.ToBsonDocument();
        var frozen = BsonClassMap.LookupClassMap(typeof(FrozenEntity));
        Assert.IsTrue(frozen.IsFrozen);

        frozen.MapInheritance();
        Assert.AreSame(frozen, DB.InterfaceCache[typeof(IFrozenMarker)]);
    }

    public interface IFrozenMarker;

    public class FrozenEntity : Entity<FrozenEntity>, IFrozenMarker;
}
