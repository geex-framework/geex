[![license](https://img.shields.io/github/license/dj-nitehawk/MongoDB.Entities?color=blue&label=license&logo=Github&style=flat-square)](https://github.com/dj-nitehawk/MongoDB.Entities/blob/master/README.md) [![nuget](https://img.shields.io/nuget/v/MongoDB.Entities?label=version&logo=NuGet&style=flat-square)](https://www.nuget.org/packages/MongoDB.Entities) [![nuget](https://img.shields.io/nuget/dt/MongoDB.Entities?color=blue&label=downloads&logo=NuGet&style=flat-square)](https://www.nuget.org/packages/MongoDB.Entities) [![tests](https://img.shields.io/azure-devops/tests/RyanGunner/MongoDB%20Entities/4?color=blue&label=tests&logo=Azure%20DevOps&style=flat-square)](https://dev.azure.com/RyanGunner/MongoDB%20Entities/_build/latest?definitionId=4) [![discord](https://img.shields.io/discord/768493765995921449?color=blue&label=discord&logo=discord&logoColor=white&style=flat-square)](https://discord.com/invite/CM5mw2G)


# MongoDB.Entities
A light-weight .net standard library which simplifies access to mongodb by abstracting away the official .net mongodb driver and providing some additional features on top of it. The API is clean and intuitive resulting in less lines of code that is more human friendly than driver code.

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

## Tracked timestamps

BSON dates store a UTC instant at millisecond precision. A tracked `DateTimeOffset` change that preserves the same UTC millisecond leaves the stored value and revision unchanged. Values with identical clock readings and different offsets represent different instants. The change tracker persists the new instant.

When a query compares a stored date with a `DateTimeOffset`, Geex should use the same UTC millisecond as the BSON serializer. For example, `12:00Z` and `20:00+08:00` select the same due payments on hosts in any time zone. Pass the offset value directly to the query.

## Geex query expressions

`ExpressionSimplifier` translates array-backed `MemoryExtensions.Contains` calls to `Enumerable.Contains`. The three-argument overload is translated when the comparer is explicitly `null`, preserving default equality for .NET 10 enumeration queries. Calls with an explicit comparer retain their original expression.

For mapped interfaces, filters and projections use the BSON member map of the registered implementation. A getter-only interface property can be queried when its implementation maps the property, including a custom element name configured with `BsonElement` or `SetElementName`. Keep computed properties without a BSON mapping in a projection after materialization.

In `row.Id == first || row.Name == second`, only the value compared with the ObjectId field is converted to a BSON ObjectId. A 24-character hexadecimal name remains a string. The same mapping applies to `ids.Contains(row.Id)`. See [query expression tests](test/TestQueryableExecutor.cs).

Geex translates `DateTime.Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, `Millisecond`, `DayOfWeek`, `DayOfYear` and `Date` in both `Where` and `Select`. For example, `query.Where(row => row.CreatedDate.Year == 2023)` runs in MongoDB. `GEEX005` warns about unsupported date properties such as `DateTime.Kind` and `DateTimeOffset.Offset` in query predicates. See the [supported expressions](../Geex.Analyzer.TestCode/QueryTests/SupportedDateTimeProperty.cs) and the [mixed predicate](../Geex.Analyzer.TestCode/QueryTests/UnsupportedDateTimePropertyInWhere.cs).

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

## More Info:
please visit the official website for detailed documentation:
## [https://mongodb-entities.com](https://mongodb-entities.com)
