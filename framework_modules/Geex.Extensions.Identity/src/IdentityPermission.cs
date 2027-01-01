using JetBrains.Annotations;

namespace Geex.Extensions.Identity
{
    public class IdentityPermission : AppPermission<IdentityPermission>
    {
        public const string Prefix = "identity";

        public IdentityPermission(string value) : base($"{Prefix}_{value}")
        {
        }

        internal IdentityPermission(string name, string value) : base(name, value)
        {
        }
        public class UserPermission : IdentityPermission
        {
            public static UserPermission Query { get; } = new("query_users");
            public static UserPermission Create { get; } = new("mutation_createUser");
            public static UserPermission Edit { get; } = new("mutation_editUser");
            public static UserPermission Delete { get; } = new("mutation_deleteUser");
            public static UserPermission ResetPassword { get; } = new("mutation_resetUserPassword");
            public static UserPermission AssignRoles { get; } = new("mutation_assignRoles");
            public static UserPermission AssignOrgs { get; } = new("mutation_assignOrgs");
            public static UserPermission Import { get; } = new("mutation_importUsers");

            public UserPermission([NotNull] string value) : base(value)
            {
            }

            internal UserPermission(string name, string value) : base(name, value)
            {
            }
        }
        public class RolePermission : IdentityPermission
        {
            public static RolePermission Query { get; } = new("query_roles");
            public static RolePermission Create { get; } = new("mutation_createRole");
            public static RolePermission Edit { get; } = new("mutation_editRole");
            public static RolePermission Delete { get; } = new("mutation_deleteRole");
            public static RolePermission SetDefault { get; } = new("mutation_setRoleDefault");
            public static RolePermission Copy { get; } = new("mutation_copyRole");

            public RolePermission([NotNull] string value) : base(value)
            {
            }

            internal RolePermission(string name, string value) : base(name, value)
            {
            }
        }
        public class OrgPermission : IdentityPermission
        {
            public static OrgPermission Query { get; } = new("query_orgs");
            public static OrgPermission Create { get; } = new("mutation_createOrg");
            public static OrgPermission Delete { get; } = new("mutation_deleteOrg");
            public static OrgPermission Import { get; } = new("mutation_importOrg");
            public static OrgPermission Edit { get; } = new("mutation_editOrg");

            public OrgPermission([NotNull] string value) : base(value)
            {
            }

            internal OrgPermission(string name, string value) : base(name, value)
            {
            }
        }
    }
}
