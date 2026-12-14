using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Entities.Tests.Models;
using Shouldly;
namespace MongoDB.Entities.Tests
{
    [TestClass]
    public class TestCacheT
    {
        [TestMethod]
        public void inheritanceShouldWork()
        {
            var parentCache = Cache<InheritanceEntity>.MemberMaps;
            var childCache = Cache<InheritanceEntityChild>.MemberMaps;
            Cache<InheritanceEntity>.CollectionName.ShouldBe(Cache<InheritanceEntityChild>.CollectionName);
            var parentClassMap = Cache<InheritanceEntity>.ClassMap;
            var childClassMap = Cache<InheritanceEntityChild>.ClassMap;
            parentClassMap.Discriminator.ShouldBe(nameof(InheritanceEntity));
            childClassMap.Discriminator.ShouldBe(nameof(InheritanceEntityChild));
            parentClassMap.DiscriminatorIsRequired.ShouldBe(true);
            childClassMap.DiscriminatorIsRequired.ShouldBe(true);
            var parent = new InheritanceEntity { Name = "parent" }.ToBsonDocument();
            var child = new InheritanceEntityChild { Name = "child" }.ToBsonDocument();
            parent["_t"].ShouldBe(Cache<InheritanceEntity>.Discriminators);
            child["_t"].ShouldBe(Cache<InheritanceEntityChild>.Discriminators);
            BsonSerializer.Deserialize<InheritanceEntity>(child).ShouldBeOfType<InheritanceEntityChild>();
            parentCache.Length.ShouldBe(4);
            childCache.Length.ShouldBe(4);
            parentCache[0].MemberName.ShouldBe(nameof(InheritanceEntity.Id));
            parentCache[1].MemberName.ShouldBe(nameof(InheritanceEntity.CreatedOn));
            parentCache[2].MemberName.ShouldBe(nameof(InheritanceEntity.ModifiedOn));
            parentCache[3].MemberName.ShouldBe(nameof(InheritanceEntity.Name));
            childCache[0].MemberName.ShouldBe(nameof(InheritanceEntityChild.Id));
            childCache[1].MemberName.ShouldBe(nameof(InheritanceEntityChild.CreatedOn));
            childCache[2].MemberName.ShouldBe(nameof(InheritanceEntityChild.ModifiedOn));
            childCache[3].MemberName.ShouldBe(nameof(InheritanceEntityChild.Name));
        }

        [TestMethod]
        public void MeasureGetTypePerformance()
        {
            List<object> items = new List<object>(10000);
            // 填充数据
            for (int i = 0; i < 100000; i++)
            {
                items.Add(i % 2 == 0 ? "string" : 123);
            }

            Stopwatch sw = Stopwatch.StartNew();
            foreach (var item in items)
            {
                Type t = item.GetType();
            }
            sw.Stop();

            Debug.WriteLine($"调用100000次GetType()耗时: {sw.ElapsedMilliseconds}毫秒");
        }
    }
}
