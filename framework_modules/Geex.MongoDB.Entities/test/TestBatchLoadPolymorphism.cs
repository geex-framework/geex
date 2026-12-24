using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Json;
using System.Threading.Tasks;
using Geex;
using Geex.Gql.Attributes;
using Geex.Gql.AutoBatchLoad;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Entities.Interceptors;
using MongoDB.Entities.Utilities;
using Shouldly;

namespace MongoDB.Entities.Tests;

[TestClass]
[DoNotParallelize]
public class TestBatchLoadPolymorphism
{
    private static readonly string[] RootKeys = { "a1", "a2", "b1", "b2", "c1", "c2" };

    [TestMethod]
    public async Task renamed_interface_and_objects_load_without_a_graphql_storage_root()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Executor.Schema.TryGetType<IObjectType>(nameof(PolyRoot), out _).ShouldBeFalse();
        var data = await fixture.QueryAsync("{ roots { kind: __typename key common { key } } }");

        var roots = data.GetProperty("roots").EnumerateArray().ToArray();
        roots.Select(root => root.GetProperty("key").GetString()).ShouldBe(RootKeys);
        roots.Select(root => root.GetProperty("kind").GetString())
            .ShouldBe(new[] { "AlphaNode", "AlphaNode", "BetaNode", "BetaNode", "AdvancedNode", "AdvancedNode" });
        foreach (var root in roots)
            root.GetProperty("common")[0].GetProperty("key").GetString().ShouldBe(root.GetProperty("key").GetString() + "-common");
        QueryCount<PolyChild>().ShouldBe(3);
    }

    [TestMethod]
    public async Task same_named_navigation_uses_each_concrete_types_batch_rule()
    {
        await using var fixture = await Fixture.CreateAsync();
        var data = await fixture.QueryAsync("""
            { roots { key
                ... on AlphaNode { related { key } }
                ... on BetaNode { related { key } }
                ... on AdvancedNode { related { key } }
            } }
            """);
        foreach (var root in data.GetProperty("roots").EnumerateArray())
        {
            var key = root.GetProperty("key").GetString()!;
            root.GetProperty("related")[0].GetProperty("key").GetString().ShouldBe(key + (key.StartsWith('b') ? "-beta" : "-alpha"));
            root.GetProperty("related").GetArrayLength().ShouldBe(1);
        }
        QueryCount<PolyChild>().ShouldBe(3);
    }

    [TestMethod]
    public async Task fragment_on_base_object_does_not_load_other_graphql_object_types()
    {
        await using var fixture = await Fixture.CreateAsync();
        var data = await fixture.QueryAsync("{ roots { key ... on AlphaNode { related { key } } } }");

        foreach (var root in data.GetProperty("roots").EnumerateArray())
            root.TryGetProperty("related", out _).ShouldBe(root.GetProperty("key").GetString()!.StartsWith('a'));
        QueryCount<PolyChild>().ShouldBe(1);
    }

    [TestMethod]
    public async Task derived_related_entity_keeps_its_navigation_generic_type()
    {
        await using var fixture = await Fixture.CreateAsync();
        var data = await fixture.QueryAsync("{ roots { key ... on AlphaNode { derivedChildren { key } } } }");

        var roots = data.GetProperty("roots").EnumerateArray().Where(root => root.TryGetProperty("derivedChildren", out _)).ToArray();
        roots.Length.ShouldBe(2);
        roots[0].GetProperty("derivedChildren")[0].GetProperty("key").GetString().ShouldBe("a1-alpha");
        roots[1].GetProperty("derivedChildren")[0].GetProperty("key").GetString().ShouldBe("a2-alpha");
        QueryCount<PolyChild>().ShouldBe(1);
    }

    [TestMethod]
    public async Task manual_and_automatic_interface_paths_merge_without_duplicate_queries()
    {
        await using var fixture = await Fixture.CreateAsync();
        var data = await fixture.QueryAsync("{ roots(manual: true) { key common { key leaves { key } } } }");

        foreach (var root in data.GetProperty("roots").EnumerateArray())
            root.GetProperty("common")[0].GetProperty("leaves")[0].GetProperty("key").GetString()
                .ShouldBe(root.GetProperty("key").GetString() + "-common-leaf");
        QueryCount<PolyChild>().ShouldBe(3);
        QueryCount<PolyLeaf>().ShouldBe(3);
    }

    [TestMethod]
    public async Task manual_nested_paths_survive_a_scalar_only_selection()
    {
        await using var fixture = await Fixture.CreateAsync();
        var data = await fixture.QueryAsync("{ roots(manual: true) { key } }");

        data.GetProperty("roots").GetArrayLength().ShouldBe(6);
        QueryCount<PolyChild>().ShouldBe(3);
        QueryCount<PolyLeaf>().ShouldBe(3);
    }

    [TestMethod]
    public async Task interface_paging_collects_all_item_aliases_and_preserves_page_bounds()
    {
        await using var fixture = await Fixture.CreateAsync();
        var data = await fixture.QueryAsync("""
            { page(skip: 1, take: 3) {
                first: items { key common { key } }
                second: items { key ... on BetaNode { related { key } } }
                totalCount
            } }
            """);

        var page = data.GetProperty("page");
        page.GetProperty("totalCount").GetInt32().ShouldBe(6);
        page.GetProperty("first").EnumerateArray().Select(root => root.GetProperty("key").GetString())
            .ShouldBe(new[] { "a2", "b1", "b2" });
        page.GetProperty("second")[1].GetProperty("related")[0].GetProperty("key").GetString().ShouldBe("b1-beta");
        page.GetProperty("first")[2].GetProperty("common")[0].GetProperty("key").GetString().ShouldBe("b2-common");
        var commands = DB.DefaultDb.GetCollection<BsonDocument>("system.profile")
            .Find(new BsonDocument("ns", DB.DefaultDb.DatabaseNamespace.DatabaseName + "." + nameof(PolyChild)))
            .Project(new BsonDocument("command", 1)).ToList();
        Console.WriteLine(string.Join(Environment.NewLine, commands.Select(command => command.ToString())));
        // HC 13 的 offset 分页预读一行 c1, 因此有三个 Common 类型组和一个 Beta.Children 组.
        QueryCount<PolyChild>().ShouldBe(4);
    }

    [DataTestMethod]
    [DataRow(false, true, 1)]
    [DataRow(true, true, 0)]
    [DataRow(false, false, 0)]
    public async Task fragment_and_field_directives_control_batch_loading(bool skip, bool include, int expectedQueries)
    {
        await using var fixture = await Fixture.CreateAsync();
        var data = await fixture.QueryAsync("""
            query($skip: Boolean!, $include: Boolean!) {
                roots { key ... on AlphaNode @include(if: $include) { related @skip(if: $skip) { key } } }
            }
            """, new Dictionary<string, object?> { ["skip"] = skip, ["include"] = include });

        var first = data.GetProperty("roots")[0];
        first.TryGetProperty("related", out _).ShouldBe(expectedQueries == 1);
        QueryCount<PolyChild>().ShouldBe(expectedQueries);
    }

    [TestMethod]
    public async Task computed_property_on_a_polymorphic_object_loads_its_dependency()
    {
        await using var fixture = await Fixture.CreateAsync();
        var data = await fixture.QueryAsync("{ roots { key ... on AlphaNode { childCount } } }");

        data.GetProperty("roots")[0].GetProperty("childCount").GetInt32().ShouldBe(1);
        data.GetProperty("roots")[1].GetProperty("childCount").GetInt32().ShouldBe(1);
        QueryCount<PolyChild>().ShouldBe(1);
    }

    [TestMethod]
    public void instance_bound_sources_are_not_replaced_by_the_first_instances_source()
    {
        var first = new CustomRoot("a", new PolyChild { Key = "a-child", ParentKey = "a" });
        var second = new CustomRoot("b", new PolyChild { Key = "b-child", ParentKey = "b" });
        var config = new BatchLoadConfig();
        config.RegisterBatchLoad(typeof(CustomRoot).GetProperty(nameof(CustomRoot.Children))!, typeof(CustomRoot));

        new[] { first, second }.AsQueryable().BatchLoadLazyQueries(config);

        first.Children.Single().Key.ShouldBe("a-child");
        second.Children.Single().Key.ShouldBe("b-child");
        first.SourceCalls.ShouldBe(1);
        second.SourceCalls.ShouldBe(1);
    }

    [TestMethod]
    public async Task captured_batch_rules_are_evaluated_for_their_own_entity()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = fixture.Context.Attach(new CapturedRoot { Key = "a1", Flavor = "alpha" });
        var second = fixture.Context.Attach(new CapturedRoot { Key = "b1", Flavor = "beta" });
        var config = new BatchLoadConfig();
        config.RegisterBatchLoad(typeof(CapturedRoot).GetProperty(nameof(CapturedRoot.Children))!, typeof(CapturedRoot));

        new[] { first, second }.AsQueryable().BatchLoadLazyQueries(config);

        first.Children.Single().Key.ShouldBe("a1-alpha");
        second.Children.Single().Key.ShouldBe("b1-beta");
        QueryCount<PolyChild>().ShouldBe(2);
    }

    [TestMethod]
    public async Task default_sources_from_different_contexts_keep_their_own_filters()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var otherContext = new DbContext();
        fixture.Context.DataFilters[typeof(PolyChild)] = new ExpressionDataFilter<PolyChild>(
            (Expression<Func<PolyChild, bool>>)(child => child.ParentKey == "a1"), null!);
        otherContext.DataFilters[typeof(PolyChild)] = new ExpressionDataFilter<PolyChild>(
            (Expression<Func<PolyChild, bool>>)(child => child.ParentKey == "a2"), null!);
        var first = fixture.Context.Attach(new AlphaRoot { Key = "a1" });
        var second = otherContext.Attach(new AlphaRoot { Key = "a2" });
        var config = new BatchLoadConfig();
        config.RegisterBatchLoad(typeof(AlphaRoot).GetProperty(nameof(AlphaRoot.Common))!, typeof(AlphaRoot));

        new[] { first, second }.AsQueryable().BatchLoadLazyQueries(config);

        first.Common.Single().Key.ShouldBe("a1-common");
        second.Common.Single().Key.ShouldBe("a2-common");
        QueryCount<PolyChild>().ShouldBe(2);
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task count_skips_navigation_loading_and_preserves_local_entities(bool useLongCount, bool addLocal)
    {
        await using var fixture = await Fixture.CreateAsync();
        if (addLocal) fixture.Context.Attach(new AlphaRoot { Key = "local" });
        var query = fixture.Context.Query<IPolyRoot>().BatchLoad(root => root.Common);

        (useLongCount ? query.LongCount() : query.Count()).ShouldBe(addLocal ? 7 : 6);
        QueryCount<PolyChild>().ShouldBe(0);
        query.ToList().Count.ShouldBe(addLocal ? 7 : 6);
        QueryCount<PolyChild>().ShouldBe(3);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task no_tracking_batch_projection_preserves_page_and_ignores_local_edits(bool paged)
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var tracked = context.Query<PolyRoot>().Single(root => root.Key == "a2");
        if (!paged) tracked.Key = "edited";
        IQueryable<PolyRoot> query = context.Query<PolyRoot>().AsNoTracking().OrderBy(root => root.Key);
        if (paged) query = query.Skip(1).Take(2);

        var rows = query.BatchLoad(root => root.Common).ThenBatchLoad(child => child.Leaves)
            .Select(root => new { Root = root, Children = root.Common.ToList() }).ToList();

        rows.Select(row => row.Root.Key).ShouldBe(paged ? new[] { "a2", "b1" } : RootKeys);
        foreach (var row in rows)
            row.Children.Single().Leaves.Single().Key.ShouldBe(row.Root.Key + "-common-leaf");
        context.MemoryDataCache[typeof(PolyRoot)].Values.Single().ShouldBeSameAs(tracked);
        context.DbDataCache[typeof(PolyRoot)].Count.ShouldBe(1);
        tracked.Key.ShouldBe(paged ? "a2" : "edited");
        AssertRelatedEntitiesUntracked(context);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task no_tracking_batch_applies_to_mapped_interfaces_and_nested_navigation(bool afterBatchLoad)
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var query = context.Query<IPolyRoot>();
        if (!afterBatchLoad) query = query.AsNoTracking();
        query = query.BatchLoad(root => root.Common).ThenBatchLoad(child => child.Leaves);
        if (afterBatchLoad) query = query.AsNoTracking();

        var roots = query.ToList();

        roots.Count.ShouldBe(RootKeys.Length);
        foreach (var root in roots)
            root.Common.Single().Leaves.Single().Key.ShouldBe(root.Key + "-common-leaf");
        QueryCount<PolyChild>().ShouldBe(3);
        QueryCount<PolyLeaf>().ShouldBe(3);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        context.DbDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
        context.Query<PolyRoot>().First().ShouldNotBeNull();
        context.MemoryDataCache[typeof(PolyRoot)].ShouldNotBeEmpty();
    }

    [TestMethod]
    public async Task no_tracking_batch_projection_does_not_attach_roots_to_an_empty_context()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var rows = context.Query<PolyRoot>().AsNoTracking().BatchLoad(root => root.Common)
            .Select(root => new { root.Key, ChildCount = root.Common.Count() }).ToList();

        rows.Count.ShouldBe(RootKeys.Length);
        rows.All(row => row.ChildCount == 1).ShouldBeTrue();
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        context.DbDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
    }

    [TestMethod]
    public async Task no_tracking_batch_keeps_default_child_queries_out_of_the_context()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var roots = context.Query<PolyRoot>().AsNoTracking()
            .BatchLoad(root => root.Common).ThenBatchLoad(child => child.Leaves).ToList();

        roots.Count.ShouldBe(RootKeys.Length);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task no_tracking_batch_scalar_loads_nested_navigations_without_local_drafts(bool byId)
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var draft = context.Attach(new PolyChild { Key = "draft", ParentKey = "a1", Flavor = "common" });
        var leaf = context.Attach(new PolyLeaf { Key = "draft-leaf", ParentKey = "a1-common" });
        var id = (await DB.Collection<PolyRoot>().Find(root => root.Key == "a1").SingleAsync()).Id;
        var query = context.Query<PolyRoot>().AsNoTracking()
            .BatchLoad(root => root.Common).ThenBatchLoad(child => child.Leaves);

        var root = byId ? await query.OneAsync(id) : query.First(item => item.Key == "a1");

        root.Common.Select(child => child.Key).ToArray().ShouldBe(new[] { "a1-common" });
        root.Common.Single().Leaves.Select(item => item.Key).ToArray().ShouldBe(new[] { "a1-common-leaf" });
        QueryCount<PolyChild>().ShouldBe(1);
        QueryCount<PolyLeaf>().ShouldBe(1);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        context.DbDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        context.MemoryDataCache[typeof(PolyChild)].Values.Single().ShouldBeSameAs(draft);
        context.MemoryDataCache[typeof(PolyLeaf)].Values.Single().ShouldBeSameAs(leaf);
        context.DbDataCache[typeof(PolyChild)].ShouldBeEmpty();
        context.DbDataCache[typeof(PolyLeaf)].ShouldBeEmpty();
    }

    [TestMethod]
    public async Task no_tracking_batch_scalar_preserves_derived_filters_and_skips_empty_results()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        context.DataFilters[typeof(PolyRoot)] = new ExpressionDataFilter<PolyRoot>(
            (Expression<Func<PolyRoot, bool>>)(item => item.Key != "a2"), null!);
        var query = context.Query<AlphaRoot>().BatchLoad(item => item.Children)
            .ThenBatchLoad(child => child.Leaves).AsNoTracking();

        query.FirstOrDefault(item => item.Key == "a2").ShouldBeNull();
        query.FirstOrDefault(item => item.Key == "b1").ShouldBeNull();
        QueryCount<PolyChild>().ShouldBe(0);
        QueryCount<PolyLeaf>().ShouldBe(0);
        var root = query.Single(item => item.Key == "a1");
        QueryCount<PolyChild>().ShouldBe(1);
        QueryCount<PolyLeaf>().ShouldBe(1);
        root.Children.Single().Leaves.Single().Key.ShouldBe("a1-alpha-leaf");
        AssertRelatedEntitiesUntracked(context);
    }

    [TestMethod]
    public async Task no_tracking_batch_preview_preserves_an_existing_edit_query_and_its_save()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        using (var writer = new DbContext())
        {
            writer.Attach(new AlphaRoot { Key = "editable" });
            await writer.SaveChanges();
        }
        var source = context.Query<IPolyRoot>();
        var editable = source.Where(item => item.Key == "editable");

        var preview = source.Where(item => item.Key == "editable").AsNoTracking().ToList();
        preview.Single().Key.ShouldBe("editable");
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        var actor = (PolyRoot)editable.First();
        actor.ParentKey = "saved";

        (await context.SaveChanges()).ModifiedCount.ShouldBe(1);
        (await DB.Collection<PolyRoot>().Find(item => item.Id == actor.Id).SingleAsync()).ParentKey.ShouldBe("saved");
    }

    [TestMethod]
    public async Task no_tracking_batch_nested_plan_stays_on_the_preview_branch()
    {
        await using var fixture = await Fixture.CreateAsync();
        var source = fixture.Context.Query<IPolyRoot>().Where(item => item.Key == "a1")
            .BatchLoad(root => root.Common);
        var preview = source.AsNoTracking().BatchLoad(root => root.Common).ThenBatchLoad(child => child.Leaves);

        preview.Count().ShouldBe(1);
        QueryCount<PolyChild>().ShouldBe(0);
        QueryCount<PolyLeaf>().ShouldBe(0);
        var row = preview.Single();
        QueryCount<PolyChild>().ShouldBe(1);
        QueryCount<PolyLeaf>().ShouldBe(1);
        row.Common.Single().Leaves.Single().Key.ShouldBe("a1-common-leaf");
        AssertRelatedEntitiesUntracked(fixture.Context);

        var actor = source.ToList().Single();
        actor.ShouldNotBeSameAs(row);
        actor.Common.Single().Key.ShouldBe("a1-common");
        QueryCount<PolyChild>().ShouldBe(2);
        QueryCount<PolyLeaf>().ShouldBe(1);
        fixture.Context.MemoryDataCache[typeof(PolyChild)].ShouldNotBeEmpty();
        fixture.Context.MemoryDataCache[typeof(PolyLeaf)].ShouldBeEmpty();
    }

    [TestMethod]
    public async Task no_tracking_batch_uses_the_registered_element_name_for_interface_queries()
    {
        if (!BsonClassMap.IsClassMapRegistered(typeof(MappedRow)))
            BsonClassMap.RegisterClassMap<MappedRow>(map =>
            {
                map.AutoMap();
                map.GetMemberMap(row => row.Label).SetElementName("saved_label");
            });
        DB.InterfaceCache[typeof(IMappedRow)] = BsonClassMap.LookupClassMap(typeof(MappedRow));
        var collection = DB.Collection<MappedRow>();
        var row = new MappedRow { Code = "external", Label = "visible" };
        await collection.InsertOneAsync(row);
        try
        {
            using var context = new DbContext();
            var query = context.Query<IMappedRow>().AsNoTracking().Where(x => x.Id == row.Id);
            query.Single().Code.ShouldBe("external");
            var projected = query.Select(x => new { x.Code, x.Label }).ToList().Single();
            projected.Code.ShouldBe("external");
            projected.Label.ShouldBe("visible");
            query.Where(x => x.Code == "external" && x.Label == "visible").Count().ShouldBe(1);
            Should.Throw<NotSupportedException>(() => query.Select(x => x.Display).ToList());
        }
        finally
        {
            await collection.DeleteOneAsync(item => item.Id == row.Id);
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task no_tracking_batch_projects_navigations_before_single_row_operators(bool first)
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var draft = context.Attach(new PolyChild { Key = "draft", ParentKey = "a1", Flavor = "common" });
        var query = context.Query<IPolyRoot>().AsNoTracking().Where(root => root.Key == "a1")
            .BatchLoad(root => root.Common).ThenBatchLoad(child => child.Leaves)
            .Select(root => new { root.Key, Leaf = root.Common.Single().Leaves.Single().Key });

        var row = first ? query.First() : query.Single();
        row.Key.ShouldBe("a1");
        row.Leaf.ShouldBe("a1-common-leaf");
        QueryCount<PolyChild>().ShouldBe(1);
        QueryCount<PolyLeaf>().ShouldBe(1);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        context.MemoryDataCache[typeof(PolyChild)].Values.Single().ShouldBeSameAs(draft);
        context.MemoryDataCache[typeof(PolyLeaf)].ShouldBeEmpty();
    }

    [TestMethod]
    public async Task ordinal_cursor_compares_stored_ids_and_plain_strings_in_their_mapped_types()
    {
        await using var fixture = await Fixture.CreateAsync();
        var query = fixture.Context.Query<PolyRoot>().AsNoTracking();
        var ids = query.OrderBy(x => x.Id).Select(x => x.Id).ToArray();
        var after = ids[1];

        query.Where(x => string.CompareOrdinal(x.Id, after) > 0).OrderBy(x => x.Id)
            .Take(2).Select(x => x.Id).ToArray().ShouldBe(ids.Skip(2).Take(2).ToArray());
        query.Where(x => string.CompareOrdinal("b1", x.Key) > 0).OrderBy(x => x.Key)
            .Select(x => x.Key).ToArray().ShouldBe(new[] { "a1", "a2" });
    }

    [TestMethod]
    public async Task no_tracking_batch_keeps_composed_projections_and_paging_in_order()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var query = context.Query<PolyRoot>().AsNoTracking().OrderBy(root => root.Key).Skip(1).Take(3)
            .BatchLoad(root => root.Common)
            .Select(root => new { root.Key, Child = root.Common.Single().Key })
            .Where(row => row.Key != "b1").Select(row => row.Child);

        query.ToList().ShouldBe(new[] { "a2-common", "b2-common" });
        QueryCount<PolyChild>().ShouldBe(2);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
    }

    [TestMethod]
    public async Task projected_query_exposes_the_projected_type_to_dynamic_consumers()
    {
        await using var fixture = await Fixture.CreateAsync();
        var keys = fixture.Context.Query<IPolyRoot>().AsNoTracking().OrderBy(root => root.Key)
            .BatchLoad(root => root.Common).Select(root => root.Common.Single().Key);

        keys.ElementType.ShouldBe(typeof(string));
        var query = keys.Provider.CreateQuery(keys.Expression);
        query.ElementType.ShouldBe(typeof(string));
        query.Cast<string>().First().ShouldBe("a1-common");
        var count = Expression.Call(typeof(Queryable), nameof(Queryable.Count), [typeof(string)], keys.Expression);
        query.Provider.Execute(count).ShouldBe(6);
        var single = Expression.Call(typeof(Queryable), nameof(Queryable.Single), [typeof(string)], keys.Expression);
        Should.Throw<InvalidOperationException>(() => query.Provider.Execute(single));
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public async Task empty_window_preserves_subsequent_operators_without_reading_the_database(int count)
    {
        await using var fixture = await Fixture.CreateAsync();
        var roots = fixture.Context.Query<IPolyRoot>();
        roots.Take(count).ToList().ShouldBeEmpty();
        roots.AsNoTracking().Take(count).Select(x => x.Key).ToList().ShouldBeEmpty();
        var keys = roots.AsNoTracking().BatchLoad(x => x.Common).Select(x => x.Common.Single().Key).Take(count);

        keys.ToList().ShouldBeEmpty();
        keys.FirstOrDefault().ShouldBeNull();
        keys.Any().ShouldBeFalse();
        keys.Count().ShouldBe(0);
        keys.DefaultIfEmpty("empty").Single().ShouldBe("empty");
        QueryCount<PolyRoot>().ShouldBe(0);
        QueryCount<PolyChild>().ShouldBe(0);
    }

    [TestMethod]
    public async Task no_tracking_page_pushes_only_across_row_preserving_selectors()
    {
        await using var fixture = await Fixture.CreateAsync();
        var keys = fixture.Context.Query<IPolyRoot>().AsNoTracking().OrderBy(root => root.Key)
            .BatchLoad(root => root.Common).Select(root => root.Common.Single().Key);

        keys.Select(key => new { key }).Skip(1).Take(1).ToList().Single().key.ShouldBe("a2-common");
        QueryCount<PolyChild>().ShouldBe(1);
        keys.Where(key => key.StartsWith("b")).Skip(1).Take(1).Single().ShouldBe("b2-common");
        keys.Select((key, index) => index).Skip(2).Take(1).Single().ShouldBe(2);
    }

    [TestMethod]
    public async Task no_tracking_batch_limits_roots_before_a_direct_first_projection()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var query = context.Query<IPolyRoot>().AsNoTracking().OrderBy(root => root.Key)
            .BatchLoad(root => root.Common)
            .Select(root => root.Common.Single().Key);

        query.FirstOrDefault().ShouldBe("a1-common");
        QueryCount<PolyChild>().ShouldBe(1);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
    }

    [TestMethod]
    public async Task no_tracking_batch_honors_projected_predicates_and_single_cardinality()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var query = context.Query<IPolyRoot>().AsNoTracking().OrderBy(root => root.Key)
            .BatchLoad(root => root.Common)
            .Select(root => new { root.Key, Child = root.Common.Single().Key });

        query.Single(row => row.Child == "b2-common").Key.ShouldBe("b2");
        query.SingleOrDefault(row => row.Child == "missing").ShouldBeNull();
        Should.Throw<InvalidOperationException>(() => query.Single());
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task no_tracking_batch_counts_projected_rows_without_loading_navigations(bool useLongCount)
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        context.Attach(new AlphaRoot { Key = "local" });
        var query = context.Query<IPolyRoot>().AsNoTracking().OrderBy(root => root.Key).Skip(1).Take(3)
            .BatchLoad(root => root.Common)
            .Select(root => new { root.Key, Child = root.Common.Single().Key });

        (useLongCount ? query.LongCount() : query.Count()).ShouldBe(3);
        QueryCount<PolyChild>().ShouldBe(0);
        AssertRelatedEntitiesUntracked(context);
    }

    [TestMethod]
    public async Task no_tracking_batch_counts_after_navigation_projection_follow_the_filtered_rows()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var keys = context.Query<IPolyRoot>().AsNoTracking().OrderBy(root => root.Key)
            .BatchLoad(root => root.Common)
            .Select(root => root.Common.Single().Key);
        var matched = keys.Where(key => key == "b2-common");

        matched.ToList().ShouldBe(new[] { "b2-common" });
        matched.Count().ShouldBe(1);
        matched.LongCount().ShouldBe(1L);
        keys.Count(key => key == "b2-common").ShouldBe(1);
        matched.Any().ShouldBeTrue();
        keys.Any(key => key == "b2-common").ShouldBeTrue();
        keys.Any(key => key == "missing").ShouldBeFalse();
        matched.Select(key => key.Length).Count().ShouldBe(1);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
    }

    [TestMethod]
    public async Task no_tracking_batch_counts_flattened_children_including_empty_and_multi_child_roots()
    {
        await using var fixture = await Fixture.CreateAsync();
        var children = DB.DefaultDb.GetCollection<BsonDocument>(nameof(PolyChild));
        await children.UpdateManyAsync(new BsonDocument("ParentKey", "a1"),
            Builders<BsonDocument>.Update.Set("Flavor", "common"));
        await children.DeleteManyAsync(new BsonDocument("ParentKey", "a2"));

        var context = fixture.Context;
        var flattened = context.Query<IPolyRoot>().AsNoTracking().OrderBy(root => root.Key).Take(2)
            .BatchLoad(root => root.Common)
            .SelectMany(root => root.Common);

        flattened.Select(child => child.Key).OrderBy(key => key).ToList()
            .ShouldBe(new[] { "a1-alpha", "a1-beta", "a1-common" });
        flattened.Count().ShouldBe(3);
        flattened.LongCount().ShouldBe(3L);
        flattened.Count(child => child.ParentKey == "a2").ShouldBe(0);
        flattened.Select(child => child.ParentKey).Distinct().Count().ShouldBe(1);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
    }

    [TestMethod]
    public async Task no_tracking_batch_scalar_after_navigation_projection_uses_the_projected_element_type()
    {
        await using var fixture = await Fixture.CreateAsync();
        var context = fixture.Context;
        var keys = context.Query<IPolyRoot>().AsNoTracking()
            .BatchLoad(root => root.Common).Select(root => root.Common.Single().Key);

        keys.Count().ShouldBe(6);
        keys.Any().ShouldBeTrue();
        QueryCount<PolyChild>().ShouldBe(0);
        keys.All(key => key.EndsWith("-common")).ShouldBeTrue();
        keys.Contains("b2-common").ShouldBeTrue();
        keys.Select(key => key.Length).Sum().ShouldBe(54);
        keys.Select(key => key.Length).Distinct().Single().ShouldBe(9);
        context.MemoryDataCache[typeof(PolyRoot)].ShouldBeEmpty();
        AssertRelatedEntitiesUntracked(context);
    }

    [TestMethod]
    public async Task interface_query_counts_multiple_object_ids_in_a_disjunction()
    {
        await using var fixture = await Fixture.CreateAsync();
        var query = fixture.Context.Query<IPolyRoot>();
        var first = query.AsNoTracking().Single(root => root.Key == "a1").Id;
        var second = query.AsNoTracking().Single(root => root.Key == "b2").Id;

        query.Count(root => root.Id == first || root.Id == second).ShouldBe(2);
        query.AsNoTracking().LongCount(root => root.Id == first || root.Id == second).ShouldBe(2);
    }

    public interface IMappedRow : IEntityBase
    {
        string Code { get; }
        string Label { get; }
        string Display { get; }
    }

    public class MappedRow : EntityBase<MappedRow>, IMappedRow
    {
        [MongoDB.Bson.Serialization.Attributes.BsonElement("external_code")]
        public string Code { get; set; } = "";
        public string Label { get; set; } = "";
        public string Display => Code + Label;
    }

    private static void AssertRelatedEntitiesUntracked(DbContext context)
    {
        context.MemoryDataCache[typeof(PolyChild)].ShouldBeEmpty();
        context.DbDataCache[typeof(PolyChild)].ShouldBeEmpty();
        context.MemoryDataCache[typeof(PolyLeaf)].ShouldBeEmpty();
        context.DbDataCache[typeof(PolyLeaf)].ShouldBeEmpty();
    }

    [TestMethod]
    public void custom_lazy_query_accepts_a_compiled_batch_delegate()
    {
        var root = new CustomRoot("a");
        Expression<Func<IQueryable<CustomRoot>, Expression<Func<PolyChild, bool>>>> batch =
            roots => child => roots.Select(parent => parent.Key).Contains(child.ParentKey);
        var lazy = new CustomLazyQuery(batch.Compile(), new[]
        {
            new PolyChild { Key = "a-child", ParentKey = "a" },
            new PolyChild { Key = "b-child", ParentKey = "b" }
        }.AsQueryable());
        root.LazyQueryCache[nameof(CustomRoot.Children)] = lazy;
        var config = new BatchLoadConfig();
        config.RegisterBatchLoad(typeof(CustomRoot).GetProperty(nameof(CustomRoot.Children))!, typeof(CustomRoot));

        new[] { root }.AsQueryable().BatchLoadLazyQueries(config);

        lazy.Source.Cast<PolyChild>().Select(child => child.Key).ShouldBe(new[] { "a-child" });
    }

    [TestMethod]
    public async Task tracking_window_applies_once_after_merging_overrides()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Context;
        var roots = db.Query<IPolyRoot>();
        var later = roots.Single(x => x.Key == "b2");
        var page = roots.OrderBy(x => x.Key).Skip(1).Take(2);
        for (var read = 0; read < 2; read++)
        {
            page.ToList().Select(x => x.Key).ShouldBe(new[] { "a2", "b1" });
            page.Select(x => x.Key).ToList().ShouldBe(new[] { "a2", "b1" });
            page.Count().ShouldBe(2);
            page.First().Key.ShouldBe("a2");
        }

        ((PolyRoot)later).Key = "a0";
        page.Select(x => x.Key).ToList().ShouldBe(new[] { "a1", "a2" });
        roots.OrderBy(x => x.Key).Skip(-1).First().ShouldBeSameAs(later);
        roots.AsNoTracking().OrderBy(x => x.Key).Skip(-1).First().Key.ShouldBe("a1");
    }

    [TestMethod]
    public async Task tracking_window_aggregates_keep_required_navigation_batches()
    {
        await using var fixture = await Fixture.CreateAsync();
        var rows = fixture.Context.Query<IPolyRoot>().OrderBy(x => x.Key).BatchLoad(x => x.Common);
        rows.Select(x => x.Common.Single().Key).Count(x => x == "b2-common").ShouldBe(1);
        QueryCount<PolyChild>().ShouldBe(3);
        rows.Sum(x => x.Common.Count()).ShouldBe(6);
        QueryCount<PolyChild>().ShouldBeLessThanOrEqualTo(6);
    }

    [TestMethod]
    public async Task projected_count_moves_only_cardinality_preserving_windows()
    {
        await using var fixture = await Fixture.CreateAsync();
        var keys = fixture.Context.Query<IPolyRoot>().AsNoTracking()
            .OrderBy(x => x.Key).BatchLoad(x => x.Common).Select(x => x.Common.Single().Key);
        keys.Skip(-1).Take(1).Count().ShouldBe(1);
        keys.Skip(1).Take(2).LongCount().ShouldBe(2);
        keys.Skip(1).Take(1).Any().ShouldBeTrue();
        QueryCount<PolyChild>().ShouldBe(0);
        keys.Skip(1).Take(1).Count(x => x == "a2-common").ShouldBe(1);
        QueryCount<PolyChild>().ShouldBe(1);
    }

    private static long QueryCount<T>() => DB.GetProfilerLogs().AsQueryable()
        .LongCount(entry => entry.ns == DB.DefaultDb.DatabaseNamespace.DatabaseName + "." + typeof(T).Name &&
                           (entry.op == "query" || entry.op == "command"));

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly DbContext _context;
        public IRequestExecutor Executor { get; }
        public DbContext Context => _context;

        private Fixture(ServiceProvider provider, DbContext context, IRequestExecutor executor)
        {
            _provider = provider;
            _context = context;
            Executor = executor;
        }

        public static async Task<Fixture> CreateAsync()
        {
            if (!BsonClassMap.IsClassMapRegistered(typeof(PolyRoot)))
            {
                BsonClassMap.RegisterClassMap<PolyRoot>(map => { map.AutoMap(); map.SetIsRootClass(true); });
                BsonClassMap.RegisterClassMap<AlphaRoot>(map => map.AutoMap());
                BsonClassMap.RegisterClassMap<BetaRoot>(map => map.AutoMap());
                BsonClassMap.RegisterClassMap<AdvancedRoot>(map => map.AutoMap());
                BsonClassMap.RegisterClassMap<PolyChild>(map => { map.AutoMap(); map.SetIsRootClass(true); });
                BsonClassMap.RegisterClassMap<SpecialChild>(map => map.AutoMap());
            }
            DB.InterfaceCache[typeof(IPolyRoot)] = BsonClassMap.LookupClassMap(typeof(PolyRoot));
            DB.InterfaceCache[typeof(IPolyChild)] = BsonClassMap.LookupClassMap(typeof(PolyChild));
            await ReplaceAsync(nameof(PolyRoot), RootKeys.Select(key => Row(key, "", key.StartsWith('b')
                ? new[] { nameof(PolyRoot), nameof(BetaRoot) }
                : key.StartsWith('c') ? new[] { nameof(PolyRoot), nameof(AlphaRoot), nameof(AdvancedRoot) }
                : new[] { nameof(PolyRoot), nameof(AlphaRoot) })));
            var children = RootKeys.SelectMany(key => new[] { "common", "alpha", "beta" }.Select(flavor =>
            {
                var child = Row(key + "-" + flavor, key, flavor == "alpha"
                    ? new[] { nameof(PolyChild), nameof(SpecialChild) } : new[] { nameof(PolyChild) });
                child["Flavor"] = flavor;
                return child;
            })).ToArray();
            await ReplaceAsync(nameof(PolyChild), children);
            await ReplaceAsync(nameof(PolyLeaf), children.Select(child => Row(child["Key"].AsString + "-leaf", child["Key"].AsString)));
            var context = new DbContext();
            var services = new ServiceCollection().AddSingleton(context).AddSingleton(new GeexCoreModuleOptions());
            services.AddGraphQLServer()
                .AddQueryType<PolyQuery>(descriptor =>
                {
                    descriptor.Name(OperationTypeNames.Query);
                    descriptor.Field(query => query.GetPage(default!))
                        .UseOffsetPaging<InterfaceType<IPolyRoot>>(options: new() { IncludeTotalCount = true });
                })
                .AddType(new InterfaceType<IPolyRoot>(descriptor =>
                {
                    descriptor.Name("NodeContract");
                    descriptor.BindFieldsExplicitly();
                    descriptor.Field(root => root.Key);
                    descriptor.Field(root => root.Common);
                }))
                .AddType(new ObjectType<AlphaRoot>(descriptor =>
                {
                    descriptor.Name("AlphaNode");
                    descriptor.BindFieldsExplicitly();
                    descriptor.Implements<InterfaceType<IPolyRoot>>();
                    descriptor.Field(root => root.Key);
                    descriptor.Field(root => root.Common);
                    descriptor.Field(root => root.Children).Name("related");
                    descriptor.Field(root => root.DerivedChildren);
                    descriptor.Field(root => root.ChildCount);
                }))
                .AddType(new ObjectType<BetaRoot>(descriptor =>
                {
                    descriptor.Name("BetaNode");
                    descriptor.BindFieldsExplicitly();
                    descriptor.Implements<InterfaceType<IPolyRoot>>();
                    descriptor.Field(root => root.Key);
                    descriptor.Field(root => root.Common);
                    descriptor.Field(root => root.Children).Name("related");
                }))
                .AddType(new ObjectType<AdvancedRoot>(descriptor =>
                {
                    descriptor.Name("AdvancedNode");
                    descriptor.BindFieldsExplicitly();
                    descriptor.Implements<InterfaceType<IPolyRoot>>();
                    descriptor.Field(root => root.Key);
                    descriptor.Field(root => root.Common);
                    descriptor.Field(root => root.Children).Name("related");
                }))
                .AddType(new InterfaceType<IPolyChild>(descriptor =>
                {
                    descriptor.Name("ChildContract");
                    descriptor.BindFieldsExplicitly();
                    descriptor.Field(child => child.Key);
                    descriptor.Field(child => child.Leaves);
                }))
                .AddType(new ObjectType<PolyChild>(descriptor =>
                {
                    descriptor.Name("ChildNode");
                    descriptor.BindFieldsExplicitly();
                    descriptor.Implements<InterfaceType<IPolyChild>>();
                    descriptor.Field(child => child.Key);
                    descriptor.Field(child => child.Leaves);
                }))
                .AddType(new ObjectType<SpecialChild>(descriptor =>
                {
                    descriptor.Name("SpecialChildNode");
                    descriptor.BindFieldsExplicitly();
                    descriptor.Implements<InterfaceType<IPolyChild>>();
                    descriptor.Field(child => child.Key);
                    descriptor.Field(child => child.Leaves);
                }))
                .AddType(new ObjectType<PolyLeaf>(descriptor =>
                {
                    descriptor.BindFieldsExplicitly();
                    descriptor.Field(leaf => leaf.Key);
                }))
                .TryAddTypeInterceptor<AutoBatchLoadTypeInterceptor>();
            var provider = services.BuildServiceProvider();
            var executor = await provider.GetRequestExecutorAsync();
            await DB.RestartProfiler();
            return new Fixture(provider, context, executor);
        }

        public async Task<JsonElement> QueryAsync(string query, Dictionary<string, object?>? variables = null)
        {
            var request = QueryRequestBuilder.New().SetQuery(query);
            if (variables != null) request.SetVariableValues(variables);
            await using var result = await Executor.ExecuteAsync(request.Create());
            result.ExpectQueryResult().Errors.ShouldBeNull(result.ToJson());
            using var document = JsonDocument.Parse(result.ToJson());
            return document.RootElement.GetProperty("data").Clone();
        }

        private static BsonDocument Row(string key, string parentKey, string[]? types = null)
        {
            var row = new BsonDocument { { "_id", ObjectId.GenerateNewId() }, { "Key", key }, { "ParentKey", parentKey } };
            if (types != null) row["_t"] = new BsonArray(types);
            return row;
        }

        private static async Task ReplaceAsync(string collectionName, IEnumerable<BsonDocument> rows)
        {
            var collection = DB.DefaultDb.GetCollection<BsonDocument>(collectionName);
            await collection.DeleteManyAsync(FilterDefinition<BsonDocument>.Empty);
            await collection.InsertManyAsync(rows);
        }

        public async ValueTask DisposeAsync()
        {
            DB.StopProfiler();
            _context.Dispose();
            await _provider.DisposeAsync();
        }
    }

    [GraphQLName(OperationTypeNames.Query)]
    public class PolyQuery
    {
        public IQueryable<IPolyRoot> GetRoots([Service] DbContext context, bool manual = false)
        {
            var query = context.Query<IPolyRoot>().OrderBy(root => root.Key);
            return manual ? query.BatchLoad(root => root.Common).ThenBatchLoad(child => child.Leaves) : query;
        }
        public IQueryable<IPolyRoot> GetPage([Service] DbContext context) => GetRoots(context);
    }

    public interface IPolyRoot : IEntityBase
    {
        string Key { get; }
        IQueryable<IPolyChild> Common { get; }
    }
    public class PolyRoot : EntityBase<PolyRoot>, IPolyRoot
    {
        protected PolyRoot() => ConfigLazyQuery(root => root.Common,
            child => child.ParentKey == Key && child.Flavor == "common",
            roots => child => roots.Select(root => root.Key).Contains(child.ParentKey) && child.Flavor == "common");
        public string Key { get; set; } = "";
        public string ParentKey { get; set; } = "";
        public IQueryable<IPolyChild> Common => LazyQuery(() => Common);
    }
    public class AlphaRoot : PolyRoot
    {
        public AlphaRoot()
        {
            ConfigLazyQuery<AlphaRoot, PolyChild>(root => root.Children, child => child.ParentKey == Key && child.Flavor == "alpha",
                roots => child => roots.Select(root => root.Key).ToList().Contains(child.ParentKey) && child.Flavor == "alpha");
            ConfigLazyQuery<AlphaRoot, SpecialChild>(root => root.DerivedChildren, child => child.ParentKey == Key,
                roots => child => roots.Select(root => root.Key).ToList().Contains(child.ParentKey));
        }
        public IQueryable<PolyChild> Children => LazyQuery(() => Children);
        public IQueryable<SpecialChild> DerivedChildren => LazyQuery(() => DerivedChildren);
        [AutoBatchLoadDependsOn(nameof(Children))]
        public int ChildCount => Children.Count();
    }
    public class BetaRoot : PolyRoot
    {
        public BetaRoot() => ConfigLazyQuery<BetaRoot, PolyChild>(root => root.Children,
            child => child.ParentKey == Key && child.Flavor == "beta",
            roots => child => roots.Select(root => root.Key).ToList().Contains(child.ParentKey) && child.Flavor == "beta");
        public IQueryable<PolyChild> Children => LazyQuery(() => Children);
    }
    public class AdvancedRoot : AlphaRoot { }
    public interface IPolyChild : IEntityBase
    {
        string Key { get; }
        string ParentKey { get; }
        string Flavor { get; }
        IQueryable<PolyLeaf> Leaves { get; }
    }
    public class PolyChild : EntityBase<PolyChild>, IPolyChild
    {
        public PolyChild() => ConfigLazyQuery(child => child.Leaves, leaf => leaf.ParentKey == Key,
            children => leaf => children.Select(child => child.Key).ToList().Contains(leaf.ParentKey));
        public string Key { get; set; } = "";
        public string ParentKey { get; set; } = "";
        public string Flavor { get; set; } = "";
        public IQueryable<PolyLeaf> Leaves => LazyQuery(() => Leaves);
    }
    public class SpecialChild : PolyChild { }
    public class PolyLeaf : EntityBase<PolyLeaf>
    {
        public string Key { get; set; } = "";
        public string ParentKey { get; set; } = "";
    }
    public class CustomRoot : EntityBase<CustomRoot>
    {
        private readonly PolyChild[] _children = Array.Empty<PolyChild>();
        public int SourceCalls { get; private set; }
        public CustomRoot() => ConfigLazyQuery(root => root.Children, child => child.ParentKey == Key,
            roots => child => roots.Select(root => root.Key).ToList().Contains(child.ParentKey),
            () => { SourceCalls++; return _children.AsQueryable(); });
        public CustomRoot(string key, params PolyChild[] children) : this() { Key = key; _children = children; }
        public string Key { get; set; } = "";
        public IQueryable<PolyChild> Children => LazyQuery(() => Children);
    }

    public class CapturedRoot : EntityBase<CapturedRoot>
    {
        public CapturedRoot() => ConfigLazyQuery(root => root.Children,
            child => child.ParentKey == Key && child.Flavor == Flavor,
            roots => child => roots.Select(root => root.Key).ToList().Contains(child.ParentKey) && child.Flavor == Flavor);
        public string Key { get; set; } = "";
        public string Flavor { get; set; } = "";
        public IQueryable<PolyChild> Children => LazyQuery(() => Children);
    }

    private sealed class CustomLazyQuery(Delegate batch, IQueryable source) : ILazyQuery
    {
        public Delegate BatchQuery => batch;
        public Func<IQueryable> DefaultSourceProvider => () => source;
        public Delegate LazyQuery => (Func<PolyChild, bool>)(_ => true);
        public object Value => Source;
        public IQueryable Source { get; set; } = source;
    }
}
