using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authorization;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;
using Geex.Extensions.Requests.MultiTenant;
using MongoDB.Driver;
using MongoDB.Entities;
using MongoDB.Entities.Interceptors;
using Geex.MultiTenant;
using Geex.Storage;
using Geex.Validation;

namespace Geex.Extensions.MultiTenant.Core.Aggregates.Tenants
{
    public partial class Tenant : Entity<Tenant>, ITenant, ISaveIntercepted
    {
        private const string DuplicateCodeMessage = "租户编码已存在";

        internal Tenant(string code, string name)
        {
            Code = code;
            Name = name;
            IsEnabled = true;
        }

        public Tenant(CreateTenantRequest request, IUnitOfWork uow) : this(request.Code, request.Name)
        {
            if (request.AllowedPermissions is { HasValue: true, Value: null })
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "请选择权限, 关闭全部权限请传空数组.");
            // The built-in roles and their grants must see the same snapshot as the initial code check.
            if (!uow.DbContext.TryEnsureTransaction())
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "创建租户及内置角色需要数据库事务支持.");
            var selected = request.AllowedPermissions.HasValue
                ? TenantPermissions.Select(request.AllowedPermissions.Value!) : TenantPermissions.Catalog;
            PermissionLimit = selected.Select(p => p.Value).ToArray();
            ExternalInfo = request.ExternalInfo;
            if (uow.Query<Tenant>().Any(x => x.Code == Code))
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: DuplicateCodeMessage);
            uow.DbContext.RequireDomainEventSuccess = true;
            uow.Attach(this);
            using var tenant = uow.GetCurrentTenant()!.Change(Code);
            var (admin, _) = Role.EnsureBuiltIns(uow, []);
            admin.UpdateRole(new UpdateRoleRequest { Id = admin.Id, Revision = admin.Revision, PermissionRevision = uow.GetEnforcer().ReadRoleGrants(admin.Id).Revision, AllowedPermissions = selected });
        }

        [HotChocolate.GraphQLIgnore]
        public string Revision { get; set => field = value ?? ""; } = "";

        // 存量租户首次写入前仍需区分具体记录.
        internal string ReviewRevision => string.IsNullOrEmpty(Revision) ? Id : Revision;

        [HotChocolate.GraphQLIgnore]
        public string[]? PermissionLimit { get; private set; }

        internal void SetPermissionLimit(TenantPermissionChange change)
        {
            PermissionLimit = TenantPermissions.Select(change.AllowedPermissions).Select(p => p.Value).ToArray();
        }

        public string Code { get; set; }
        public string Name { get; set; }
        public bool IsEnabled
        {
            get;
            set
            {
                if (field != value && DbContext != null)
                    SessionStamp = Guid.NewGuid().ToString("N");
                field = value;
            }
        }
        public JsonNode? ExternalInfo { get; set; }

        [HotChocolate.GraphQLIgnore]
        public string? SessionStamp { get; private set; }

        Task ISaveIntercepted.InterceptOnSave(IEntityBase? originalValue, TrackedSaveContext context)
        {
            if (originalValue == null) context.ResolveWriteError = ResolveCreateError;
            return Task.CompletedTask;
        }

        private static async Task<Exception?> ResolveCreateError(IEnumerable<IEntityBase> created, MongoException error,
            CancellationToken cancellation)
        {
            int? code = error switch
            {
                MongoCommandException command => command.Code,
                MongoWriteException { WriteConcernError: null } write => write.WriteError?.Code,
                _ => null
            };
            if (code is not (112 or 11000)) return null;

            // Built-in roles can collide before the winning transaction commits the tenant.
            var db = created.First().DbContext;
            var filter = Builders<Tenant>.Filter;
            var duplicate = filter.Or(created.Cast<Tenant>().Select(t => filter.Eq(x => x.Code, t.Code) & filter.Ne(x => x.Id, t.Id)));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromMilliseconds(500));
            try
            {
                for (var delay = 10; ; delay *= 2)
                {
                    if (await db.Collection<Tenant>().WithReadPreference(ReadPreference.Primary)
                        .Find(duplicate).AnyAsync(deadline.Token))
                        return new BusinessException(GeexExceptionType.ValidationFailed, error, DuplicateCodeMessage);
                    if (code != 112 || delay > 80) return null;
                    await Task.Delay(delay, deadline.Token);
                }
            }
            catch (Exception ex) when (ex is MongoException or TimeoutException or OperationCanceledException)
            {
                return null;
            }
        }

        public override Task<ValidationResult> Validate(CancellationToken cancellation = default)
        {
            if (string.IsNullOrWhiteSpace(Code))
                return Task.FromResult(new ValidationResult("Invalid tenant code", [nameof(Code)]));

            if (string.IsNullOrWhiteSpace(Name))
                return Task.FromResult(new ValidationResult("Invalid tenant name", [nameof(Name)]));

            return Task.FromResult(ValidationResult.Success);
        }
    }
}
