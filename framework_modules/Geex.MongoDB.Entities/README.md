[![license](https://img.shields.io/github/license/dj-nitehawk/MongoDB.Entities?color=blue&label=license&logo=Github&style=flat-square)](https://github.com/dj-nitehawk/MongoDB.Entities/blob/master/README.md) [![nuget](https://img.shields.io/nuget/v/MongoDB.Entities?label=version&logo=NuGet&style=flat-square)](https://www.nuget.org/packages/MongoDB.Entities) [![nuget](https://img.shields.io/nuget/dt/MongoDB.Entities?color=blue&label=downloads&logo=NuGet&style=flat-square)](https://www.nuget.org/packages/MongoDB.Entities) [![tests](https://img.shields.io/azure-devops/tests/RyanGunner/MongoDB%20Entities/4?color=blue&label=tests&logo=Azure%20DevOps&style=flat-square)](https://dev.azure.com/RyanGunner/MongoDB%20Entities/_build/latest?definitionId=4) [![discord](https://img.shields.io/discord/768493765995921449?color=blue&label=discord&logo=discord&logoColor=white&style=flat-square)](https://discord.com/invite/CM5mw2G)


# MongoDB.Entities
A light-weight .net standard library which simplifies access to mongodb by abstracting away the official .net mongodb driver and providing some additional features on top of it. The API is clean and intuitive resulting in less lines of code that is more human friendly than driver code.

## Automatic transactions

When the first read must share a transaction with later writes, call `work.DbContext.TryEnsureTransaction()` before that read. It joins the active transaction or starts one for the next `SaveChanges()`. An explicit transaction keeps its original owner. On deployments without transaction support, the method returns `false`. If the operation requires atomicity, reject it before applying changes.

If MongoDB reports an unknown commit result, the context retries only the commit. This also applies when a tracked revisioned delete starts and commits its own transaction.

## Explicit transactions

On a replica set or sharded cluster, the scope that starts an explicit transaction owns it. Call `SaveChanges()` to persist each batch inside the transaction and `CommitExplicitTransaction()` once after the last successful batch. Disposing the owning scope without committing rolls back the transaction. A nested call to `StartExplicitTransaction()` joins the current transaction. Disposing the nested scope leaves the outer transaction open.

```csharp
await using (work.StartExplicitTransaction())
{
    await work.Request(command);
    await work.SaveChanges();
    await work.CommitExplicitTransaction();
}
```

When upgrading to Geex 11, check every explicit transaction for a commit on the successful path. After a rollback, retry with a new unit of work. If an operation requires atomic writes across documents, use a deployment with transaction support.

See [tracked saves and optimistic concurrency](src/Documentation/OptimisticConcurrency.md) for the order of domain events, save hooks, validation, and revision checks. The [Geex 11 migration guide](src/Documentation/OptimisticConcurrency.md#保存扩展迁移) covers related writes, cache refreshes, and rollback notifications.

In Geex, deleting more than one persisted record through a single ID list, entity collection or predicate requires transaction support. Without it, the unit of work rejects the batch before detaching the first target. Discarding drafts and deleting one persisted record can still share a call.

Without transaction support, Geex defers deletion of a single ordinary record until `SaveChanges`. Queries created in that unit of work after the deletion exclude the pending record, including the default source of a lazy navigation. Deleting a revisioned record requires transaction support.

## Tracked timestamps

BSON dates store a UTC instant at millisecond precision. A tracked `DateTimeOffset` change that preserves the same UTC millisecond leaves the stored value and revision unchanged. Values with identical clock readings and different offsets represent different instants. The change tracker persists the new instant.

When a query compares a stored date with a `DateTimeOffset`, Geex should use the same UTC millisecond as the BSON serializer. For example, `12:00Z` and `20:00+08:00` select the same due payments on hosts in any time zone. Pass the offset value directly to the query.

Use `RevisionFilter.For<Order>(reviewedRevision)` alongside the target ID and business conditions for a conditional write in a transaction. If the expected version is empty, the filter matches a missing field, BSON null or an empty string. A nonempty version must match the mapped BSON field exactly. Treat a zero match count as a conflict. Tracked updates and deletes apply this rule automatically.

## Geex query expressions

Integer division and conversions from floating-point or decimal values to `int`, `long`, `int?` or `long?` truncate toward zero before filtering, sorting and paging. Division of 64-bit integers preserves the exact integer quotient. Lifting an integer to its nullable type preserves its BSON representation.

For example, `int? Pairs => Stock / 2` yields `-2` for `-5` and preserves null. If either operand is null, `<`, `<=`, `>` and `>=` return false, so `row.Pairs < 0` excludes unknown stock. Use `Stock / 2.0` for a fractional result. See [nullable arithmetic tests](test/TestNullableArithmetic.cs).

`rows.Where(x => x.Pairs.HasValue).Select(x => x.Pairs.Value)` returns the computed values, including zero. A missing field and an explicit `null` both make `HasValue` false.

When `Select` reads a missing field as a string or a nullable value type, it returns `null` even on the first row. `Distinct()` groups this value with explicit BSON `null`. This also applies to members of anonymous objects, constructor arguments and member initializers. For a missing field, `null`, `""` and two copies of `"ready"`, both `rows.Select(x => x.Reference).Distinct().Count()` and `rows.Select(x => new { x.Reference }).Distinct().Count()` return `3`. See [projection tests](test/TestScalarProjection.cs).

`ExpressionSimplifier` translates array-backed `MemoryExtensions.Contains` calls to `Enumerable.Contains`. The three-argument overload is translated when the comparer is explicitly `null`, preserving default equality for .NET 10 enumeration queries. Calls with an explicit comparer retain their original expression.

For mapped interfaces, filters and projections use the BSON member map of the registered implementation, including custom names configured with `BsonElement` or `SetElementName`.

In `row.Id == first || row.Name == second`, only the value compared with the ObjectId field is converted to a BSON ObjectId. A 24-character hexadecimal name remains a string. The same mapping applies to `ids.Contains(row.Id)`. See [query expression tests](test/TestQueryableExecutor.cs).

String operations on an ObjectId-backed string use its 24-character lowercase hexadecimal text. For example, `row.Id.StartsWith("aa")` filters on the prefix before paging, including when a GraphQL filter supplies the prefix. Comparisons with text also work after projection, as in `rows.Select(x => x.Id).Where(id => allowed.Contains(id))`. After `rows.Select(x => new { Id = x.Link })`, filtering, ordering and `Distinct()` use the projected link. Direct equality with an ID constant, membership in a constant list and sorting on the mapped field still use the stored ObjectId. See [ObjectId string queries](test/TestObjectIdStrings.cs).

Geex translates `DateTime.Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, `Millisecond`, `DayOfWeek`, `DayOfYear` and `Date` in both `Where` and `Select`. For example, `query.Where(row => row.CreatedDate.Year == 2023)` runs in MongoDB. `GEEX005` warns about unsupported date properties such as `DateTime.Kind` and `DateTimeOffset.Offset` in query predicates. See the [supported expressions](../Geex.Analyzer.TestCode/QueryTests/SupportedDateTimeProperty.cs) and the [mixed predicate](../Geex.Analyzer.TestCode/QueryTests/UnsupportedDateTimePropertyInWhere.cs).

For `rows.OrderBy(x => x.Finish.Minute).ThenBy(x => x.Id).Skip(10).Take(5)`, MongoDB evaluates the minute and sorts the rows before selecting the page. A sort that uses only mapped fields keeps their stored paths so MongoDB can use a matching index. See [sorting and paging tests](test/TestQueryScalarArithmetic.cs).

## Computed properties

The provider evaluates projections over captured in-memory collections locally. For example, in `rows.Where(row => selected.Select(item => item.LocalCode).Contains(row.Code))`, a CLR-only getter on a local item is valid. A getter on the database row still requires a supported translation.

In Geex 11, write the business rule once in a read-only getter. Reference the matching `Geex.Analyzer` version in the project that defines the entity and rebuild that project. Geex extensions and the module template already include the generator.

```csharp
public int Remaining => Stock - Reserved;
public bool Ready => Remaining > 0 && !Paused;
```

```csharp
var ready = db.Query<Inventory>().Where(item => item.Ready);
var count = ready.Count();
var page = ready.OrderByDescending(item => item.Remaining)
    .ThenBy(item => item.Code).Skip(20).Take(10)
    .Select(item => new { item.Code, item.Remaining }).ToList();
```

The [source generator](../Geex.Analyzer/src/SourceGenerator/QueryPropertyGenerator.cs) binds accessible, nonvirtual scalar getters on non-generic `IEntityBase` classes. Use an expression body or a single return statement. Supported expressions include property aliases, constants, enum comparisons, arithmetic, logical operators, conditional expressions, null coalescing and other supported getters on the same entity. The entity assembly registers these expressions when loaded. Referencing the analyzer only from a host that consumes a precompiled entity does not generate its getters.

The [query provider](src/InnerQuery/QueryPropertyExpander.cs) resolves the concrete getter for interface queries. An existing BSON mapping takes precedence. Otherwise the provider substitutes the getter expression before translating to MongoDB. Stored field sorts can use ordinary sort keys. Calculated keys are evaluated over the matching documents before paging. Ordinary CLR reads still run the getter.

When a tracked query filters rows before paging, MongoDB evaluates those filters on persisted rows using the mapped values. Repeating the query reuses unchanged instances. Geex evaluates the same filters locally on new and edited rows, then orders and pages the combined results. For a mapped read-only property, the merge uses the stored sort key for unchanged rows and the getter for new and edited rows. For example, a persisted priority of 77 sorts above a draft priority of 60 in descending order, even if the getter on the persisted row now returns 15. See [tracked paging tests](test/TestQueryProperties.cs).

Equality expressions treat a missing nullable or reference field like BSON `null`. For example, `bool Pending => FinishedAt == null` matches both representations. This also applies to a list of constants containing `null`. An empty string and a stored zero remain distinct from `null`.

Division uses the C# result type. For `uint Units`, `Units / 2u` yields `2` when `Units` is `5`. A `uint?` operand propagates `null`. Choose a BSON representation that holds the full range of stored values. See the [missing-field and division tests](test/TestNullableArithmetic.cs).

`rows.Min(x => x.Remaining)` and `rows.Max(x => x.Remaining)` use the same projection as `rows.Select(x => x.Remaining).Min()` and `.Max()`. Both tracked and no-tracking queries accept a stored field or a translatable getter. The selector's result type determines the aggregate overload.

In v11, an empty query with `AsNoTracking()` follows the same LINQ rules as a tracked query. `Min`, `Max` and `Average` throw `InvalidOperationException` for non-nullable value results on an empty sequence. Nullable results are null when no value is available, including a sequence of only nulls. `Sum` returns zero in both cases, including for nullable numbers. If a report previously relied on zero for an empty minimum, use `rows.Min(x => (int?)x.Remaining) ?? 0`. Keep the nullable result to distinguish an empty selection from an actual zero.

An unsupported unmapped property or a recursive dependency fails the database query. Keep service calls, navigation reads and arbitrary methods out of database predicates. For a bounded GraphQL list, see [explicit PostFilter](../../docs/GraphQL列表筛选.md#显式使用-postfilter). See [query examples and regression tests](test/TestQueryProperties.cs).

### Nullable flags and string length

A computed `!flag` keeps a nullable flag null when the stored field is null or missing. A computed `name.Length` counts UTF-16 code units, so a supplementary character such as `😀` contributes two. Filters, projections and sort keys use the same expressions. See the [computed property tests](test/TestQueryProperties.cs).

### Dates and scalar constants

A getter such as `TimeSpan? Duration => FinishedAt - StartedAt;` works for matching `DateTime` or `DateTimeOffset` operands, including nullable dates. The provider converts the difference from BSON milliseconds to .NET ticks before comparing it with a duration. For a date plus or minus a duration the provider converts ticks back to milliseconds. BSON dates retain millisecond precision. Missing dates propagate null.

The provider emits BSON numbers for `float` literals and supported small integral and enum constants. Prefer expressions that preserve the operand types. The generator leaves unsupported conversions and duration multiplication or division to CLR code. For an example of a translated filter, projection and sort see the [scalar arithmetic tests](test/TestQueryScalarArithmetic.cs).

### Query diagnostics

Reference the matching `Geex.Analyzer` in the project that builds the query. `GEEX012` is a warning at a query use site. It explains why the generator cannot expand a getter and shows the dependency path. For example, `query.Where(item => item.CanDispatch)` in the [consumer example](../Geex.Analyzer.TestCode/QueryTests/ComputedPropertyQueries.cs) reports `CanDispatch -> Allowed` because `Allowed` calls `CheckPermissions()`. Reading the same property on a loaded object is valid.

The [query analyzer](../Geex.Analyzer/src/Analyzers/NotSupportedQueryAnalyzer.cs) checks predicates such as `Where`, `WhereIf` and `Any`, sort keys and projections. It also checks direct GraphQL filter and sort selectors. Only a direct [GraphQL filter](../../docs/GraphQL列表筛选.md#处理-geex012) can offer the `PostFilterField` fix. For LINQ, choose a translatable expression or explicitly bound the candidates before evaluating locally. Apply a local sort to the full candidate set before paging.

`GEEX003` through `GEEX005` and `GEEX012` share the same LINQ execution checks. An `IQueryable<T>` parameter represents a provider query until reassigned. The analyzer follows local aliases, simple getters and initializers. `AsNoTracking()` preserves the source. `SelectList` projects on the source and returns a local list. `ToList().AsQueryable()` still runs locally. `AsEnumerable()` switches subsequent LINQ operators to local execution without loading the sequence. Calling `AsQueryable()` immediately on that sequence can recover the original provider.

The analyzer uses the getter source and explicit BSON mappings visible in the current compilation. It skips unknown implementations, getters available only as metadata, mixed local/provider sources and entity navigation sources that may already have been batch loaded. Runtime mappings and the provider still determine whether the complete query translates.

## Entity discriminators

Geex registers the BSON discriminator for every mapped `IEntityBase` type when the driver creates its class map. Serializing a root entity directly now writes `_t` as well. Derived entities retain their type when read through the root type. See [the inheritance round trip](test/TestCacheT.cs).

The Geex save path already writes `_t`. This change leaves existing documents untouched. If you import raw BSON, preserve the discriminator when a collection contains several concrete types. A missing discriminator alone cannot identify which derived type to restore.

## Lazy navigation and BatchLoad

Configure navigation properties with `ConfigLazyQuery` in the entity's parameterless constructor. Public, protected and private constructors are supported. The framework initializes missing navigation metadata when a manual `BatchLoad` or GraphQL automatic batch load first plans a query, including mapped interfaces and inherited navigation properties. Entity static constructors and startup warm-up instances are unnecessary.

Cold initialization constructs one detached instance per concrete type and publishes its metadata only after construction succeeds. Keep the parameterless constructor limited to instance initialization and navigation configuration; it must not query a database or require a `DbContext`. Data sources are not evaluated, and lazy query objects and expressions remain owned by each real entity. Successful initialization and initialization failures are cached. Already registered navigation metadata does not require another instance. Entities without a parameterless constructor must register their navigation metadata before query planning and still configure lazy queries on their real instances.

GraphQL automatic batch loading uses `GeexCoreModuleOptions.AutoBatchLoad` when the field has no setting. An explicit `UseAutoBatchLoad(true)` or `UseAutoBatchLoad(false)` overrides that default.

Automatic navigation plans use the compiled GraphQL selections and each object type's CLR `RuntimeType`. Interface implementations, renamed GraphQL types, fragments, aliases and directives retain their selection scope. The BSON storage root does not need a GraphQL object type. Manual `BatchLoad`/`ThenBatchLoad` paths merge with automatic paths, including nested paths omitted from the GraphQL selection.

Execution groups compatible navigation queries by the actual entity type and `DbContext`, preserving the navigation's parent and related generic types. Framework default sources with equivalent batch rules can share a batch. Custom sources and rules that capture instance state are evaluated separately to preserve each instance's data source and filtering semantics. For tracked root queries, `Count`/`LongCount` skip batch preloading while retaining the context's local entity view. Offset pagination retains Hot Chocolate's standard extra-row lookahead.

For read-only results, use the query returned by `AsNoTracking()` before calling `Select`. The returned branch keeps the filters and registered batch paths. Other branches of the same query retain their tracking settings, so you can still edit and save entities loaded through a tracked branch.

The setting applies to mapped interfaces and nested `BatchLoad` paths that use the default `DbContext` source. When `First`, `Single` or `OneAsync` returns an entity, the query preloads those paths from persisted data without adding the results to the context cache. A DTO projection uses the page returned by the database and leaves locally edited instances and snapshots untouched. For one-to-one projections, `Select(...).Skip(n).Take(m)` loads only the page's navigations. An indexed selector, a filter over projected values or a `SelectMany` keeps its original position relative to the window. A nonpositive `Take` yields an empty input for subsequent LINQ operators. Dynamic consumers can use `IQueryable.ElementType` and the non-generic provider methods with the same projection as a typed query. Custom navigation sources control their own tracking.

For a no-tracking DTO query, apply root filters, ordering and paging before the first `Select` or `SelectMany` to bound the rows loaded from MongoDB. The query batch loads the requested paths on those roots, then applies the projection and any following DTO operators in order. Scalar operators such as `First`, `Single`, `Count`, `LongCount`, `Any` and `Sum` use the same projected sequence. A count immediately following a row-preserving `Select` can skip that projection. Filtering a DTO, removing duplicates or flattening a collection with `SelectMany` changes which rows count, so those operations run before the count.

Regression tests are in `test/TestLazyQueryMetadata.cs`, `test/TestBatchLoadColdStart.cs` and `test/TestBatchLoadPolymorphism.cs`, alongside the existing BatchLoad tests and `Geex.Tests/FeatureTests/CoreBatchLoad.Api.Tests.cs`. Identity coverage is in `Geex.Tests/FeatureTests/Identity.Role.Api.Tests.cs` and `Geex.Tests/SchemaTests/RoleLazyQuery.Tests.cs`; the runner checks role member queries with automatic batch loading enabled and disabled, and initializes Role navigation metadata in a separate test process. From the repository root, run the PowerShell 7 runner below. It snapshots the source, builds both test projects and their dependencies, and runs the selected tests inside Linux .NET 10 SDK containers with dedicated MongoDB and Redis instances. No host ports are published. The databases and profiling state are disposable and isolated. Each run saves its scope, source hash, discovered case IDs, build logs and TRX results under `.test-evidence/<runId>/`, and checks that the planned and executed case sets match.

```powershell
./scripts/testing/test-batchload.ps1
```

The runner reads the local NuGet cache and restores missing packages from NuGet. An independent reviewer uses `-Stage INDEPENDENT_ACCEPTANCE` for a separate run of this scope. These regressions cover framework behavior and the GraphQL HTTP API; they do not replace deployed application or final project acceptance.

When running only the BatchLoad tests directly with `dotnet test`, set `GEEX_ORM_TEST_MONGO` to a MongoDB URI with a dedicated disposable database name. The [test initializer](test/Init.cs) uses this URI for the default database. Tests replace fixture documents and change profiling settings. Multi-database tests configure their own connections.

Run `pwsh -NoProfile -File scripts/testing/test-server.ps1 -Suite Orm` from the Geex repository root for the [integration suite](../../scripts/testing/practices.md#公共仓库-pr). The [commit recovery tests](test/TestCommitRecovery.cs) use a disposable replica set with test commands enabled. They match the server process ID before injecting uncertain commit receipts and check the published book and notification from an independent reader. A run without this dedicated configuration reports these cases as inconclusive.

## More Info:
please visit the official website for detailed documentation:
## [https://mongodb-entities.com](https://mongodb-entities.com)
