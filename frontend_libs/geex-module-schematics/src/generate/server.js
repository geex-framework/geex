function section(name, fields, indent = "    ") {
  return [`// <geex:${name}>`, ...fields, `// </geex:${name}>`].map(line => indent + line).join("\n");
}

function guard(field, edit) {
  const { name, type } = field;
  if (edit ? field.edit !== "required" : field.create !== "required" || type !== "string") return [];
  const value = `request.${name}`;
  const invalid = type === "string"
    ? `string.IsNullOrWhiteSpace(${value}${edit ? ".Value" : ""})`
    : `${value}.Value == null`;
  return [
    `if (${edit ? value + ".HasValue && " : ""}${invalid})`,
    `    throw new global::Geex.BusinessException(global::Geex.GeexExceptionType.ValidationFailed, message: "${name} is required.");`,
  ];
}

exports.serverFiles = ({ namespace: ns, module, entity: E, alias, operation, fields, frameworkReference }) => {
  const edit = fields.filter(f => f.edit !== "omit");
  const filter = fields.filter(f => f.filter);
  const requests = {
    Create: fields.map(f => `public ${f.create === "required" ? "required " : ""}${f.type}${f.create === "optional" ? "?" : ""} ${f.name} { get; init; }`),
    Edit: edit.map(f => `public Optional<${f.type}?> ${f.name} { get; init; }`),
    Query: filter.map(f => `public ${f.type}? ${f.name} { get; init; }`),
  };
  const result = {};
  // A namespace-scoped alias takes precedence over parent namespaces and implicit System imports.
  const entityBinding = `using ${E} = global::${ns}.Entities.${E};`;
  const permission = `global::${ns}.${module}Permission`;
  for (const [kind, properties] of Object.entries(requests)) {
    result[`Abstractions/Requests/${kind}${E}.Request.cs`] = `${kind === "Edit" ? "using HotChocolate;\n\n" : ""}namespace ${ns}.Requests;

public sealed partial record ${kind}${E}Request
{
${kind === "Edit" ? "    public required string Id { get; init; }\n    public required string Revision { get; init; }\n" : ""}${section("fields", properties)}
}`;
  }
  result[`${ns}.csproj`] = `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup Label="GeexFrameworkReference">
    ${frameworkReference}
    <PackageReference Include="Geex.Analyzer" Version="11.0.0" />
  </ItemGroup>
</Project>`;

  result[`${module}.Module.cs`] = `using Geex;
using Volo.Abp.Modularity;

namespace ${ns};

[DependsOn(typeof(global::Geex.Common.GeexCommonModule))]
public class ${module}Module : GeexModule<${module}Module> { }`;

  result[`${module}.Permission.cs`] = `using Geex;
using Geex.Extensions.Authorization;

namespace ${ns};

public class ${module}Permission : AppPermission<${module}Permission>
{
    public ${module}Permission(string value) : base($"${alias}_{value}") { }

    public static ${module}Permission Query { get; } = new("query_${operation}");
    public static ${module}Permission Create { get; } = new("mutation_create${E}");
    public static ${module}Permission Edit { get; } = new("mutation_edit${E}");
}`;

  const nullable = f => f.create === "optional" || f.edit === "clearable";
  result[`Entities/${E}.cs`] = `using Geex;
using Geex.Storage;
using ${ns}.Requests;

namespace ${ns}.Entities;

public partial class ${E} : Entity<${E}>, global::MongoDB.Entities.IRevisioned
{
    protected ${E}() { }

    public ${E}(Create${E}Request request, global::Geex.IUnitOfWork uow) : this()
    {
${section("create", [...fields.flatMap(f => guard(f, false)), ...fields.map(f => `${f.name} = request.${f.name};`)], "        ")}
        uow.Attach(this);
    }

    public string Revision { get; set => field = value ?? ""; } = "";
${section("properties", fields.map(f => `public ${f.type}${nullable(f) ? "?" : ""} ${f.name} { get; private set; }${!nullable(f) && f.type === "string" ? " = null!;" : ""}`))}

    public void Edit(Edit${E}Request request)
    {
        this.RequireRevision(request.Id, request.Revision);
${section("edit", [...edit.flatMap(f => guard(f, true)), ...edit.map(f => {
    const unwrap = nullable(f) ? "" : f.type === "string" ? "!" : "!.Value";
    return `if (request.${f.name}.HasValue) ${f.name} = request.${f.name}.Value${unwrap};`;
  })], "        ")}
    }
}`;

  result[`Entities/${E}.Convention.cs`] = `using Geex;
using HotChocolate.Types;
using MongoDB.Bson.Serialization;

namespace ${ns}.Entities;

public partial class ${E}
{
    public class Mapping : BsonConfig<${E}>
    {
        protected override void Map(BsonClassMap<${E}> map, BsonIndexConfig<${E}> indexes)
        {
            map.SetIsRootClass(true);
            map.AutoMap();
            indexes.MapEntityDefaultIndex();
        }
    }

    public class GraphType : global::Geex.GqlConfig.Object<${E}>
    {
        protected override void Configure(IObjectTypeDescriptor<${E}> descriptor)
        {
            descriptor.BindFieldsImplicitly();
            base.Configure(descriptor);
        }
    }
}`;

  const imports = `using Geex;
using Geex.Common;
using Geex.Gql.Types;
using HotChocolate.Types;
using ${ns}.Entities;
using ${ns}.Requests;

namespace ${ns}.Gql;

${entityBinding}`;
  result[`Gql/${E}.Query.cs`] = `${imports}

public class ${E}Query(global::Geex.IUnitOfWork uow) : QueryExtension<${E}Query>
{
    protected override void Configure(IObjectTypeDescriptor<${E}Query> descriptor)
    {
        descriptor.Field(x => x.${E}(default!)).Authorize(${permission}.Query)
            .UseOffsetPaging<ObjectType<${E}>>();
        descriptor.Field(x => x.${E}ById(default!)).Authorize(${permission}.Query);
        base.Configure(descriptor);
    }

    [global::HotChocolate.GraphQLName("${operation}")]
    public IQueryable<${E}> ${E}(Query${E}Request request)
    {
        var query = uow.Query<${E}>();
${section("filters", filter.map(f => f.type === "string"
    ? `if (!string.IsNullOrWhiteSpace(request.${f.name})) query = query.Where(x => x.${f.name} != null && x.${f.name}.Contains(request.${f.name}));`
    : `if (request.${f.name}.HasValue) query = query.Where(x => x.${f.name} == request.${f.name}.Value);`), "        ")}
        return query.OrderByDescending(x => x.Id);
    }

    [global::HotChocolate.GraphQLName("${operation}ById")]
    public ${E}? ${E}ById(string id) => uow.Query<${E}>().FirstOrDefault(x => x.Id == id);
}`;
  result[`Gql/${E}.Mutation.cs`] = `${imports}

public class ${E}Mutation(global::Geex.IUnitOfWork uow) : MutationExtension<${E}Mutation>
{
    protected override void Configure(IObjectTypeDescriptor<${E}Mutation> descriptor)
    {
        descriptor.Field(x => x.Create${E}(default!)).Authorize(${permission}.Create);
        descriptor.Field(x => x.Edit${E}(default!)).Authorize(${permission}.Edit);
        base.Configure(descriptor);
    }

    public ${E} Create${E}(Create${E}Request request) => uow.Create(request);

    public ${E} Edit${E}(Edit${E}Request request)
    {
        var entity = uow.Query<${E}>().GetById(request.Id)
            ?? throw new global::Geex.BusinessException(global::Geex.GeexExceptionType.NotFound);
        entity.Edit(request);
        return entity;
    }
}`;
  return result;
};
