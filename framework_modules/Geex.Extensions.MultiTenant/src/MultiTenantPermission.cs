using Geex.MultiTenant;

namespace Geex.Extensions.MultiTenant.Api
{
    public class MultiTenantPermission : AppPermission<MultiTenantPermission>
    {
        /// <inheritdoc />
        public MultiTenantPermission(string value) : base($"{TenantPermissions.ManagementModule}_{value}")
        {
        }

        internal MultiTenantPermission(string name, string value) : base(name, value)
        {
        }
        public class TenantPermission : MultiTenantPermission
        {
            public static TenantPermission Query { get; } = new("query_tenants");
            public static TenantPermission Create { get; } = new("mutation_createTenant");
            public static TenantPermission Edit { get; } = new("mutation_editTenant");

            /// <inheritdoc />
            public TenantPermission(string value) : base(value)
            {
            }

            internal TenantPermission(string name, string value) : base(name, value)
            {
            }
        }
    }
}
