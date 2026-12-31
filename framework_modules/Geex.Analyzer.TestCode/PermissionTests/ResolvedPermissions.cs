namespace Geex.Analyzer.TestCode.PermissionTests
{
    public class ResolvedPermissions : AppPermission<ResolvedPermissions>
    {
        private const string Prefix = "orders";

        public ResolvedPermissions(string value) : base($"{Prefix}_{value}") { }

        public static ResolvedPermissions Read { get; } = new("query_read");
        public static ResolvedPermissions Invalid { get; } = new("orders_query_read");
    }

    public class PrimaryPermissions(string suffix) : AppPermission<PrimaryPermissions>("stock_" + suffix)
    {
        public static PrimaryPermissions Read { get; } = new("query_read");
        public static PrimaryPermissions Invalid { get; } = new("bad");
        public static PrimaryPermissions Create => new("mutation_create");
        public static PrimaryPermissions MissingObject => new("write");
        public static PrimaryPermissions ByGetter { get { return new PrimaryPermissions("short"); } }
        public static PrimaryPermissions Grouped { get; } = (new PrimaryPermissions("grouped"));
        public static PrimaryPermissions Unknown => new(System.Environment.MachineName);
    }

    public class InheritedPermission : ResolvedPermissions
    {
        public InheritedPermission(string value) : base(value) { }

        public static InheritedPermission Duplicate { get; } = new("orders_" + "query_inherited");
    }

    public class RuntimePermissions : AppPermission<RuntimePermissions>
    {
        public RuntimePermissions([System.Diagnostics.CodeAnalysis.NotNull] string value)
            : base($"{typeof(RuntimePermissions).Name.ToLowerInvariant()}_{value}") { }

        public static RuntimePermissions Approve { get; } = new("mutation_approve");
    }

    public class ForwardedPermissions : AppPermission<ForwardedPermissions>
    {
        public ForwardedPermissions(string value) : this("orders", value) { }
        private ForwardedPermissions(string module, string suffix) : base($"{module}_{suffix}") { }

        public static ForwardedPermissions Read { get; } = new("query_read");
        public static ForwardedPermissions Duplicate { get; } = new("orders_query_forwarded");
    }

    public class NamedPermissions : AppPermission<NamedPermissions>
    {
        public NamedPermissions(string name, string value) : base(name, value) { }

        public static NamedPermissions Read { get; } = new("Read", "orders_query_read");
        public static NamedPermissions Invalid { get; } = new(value: "bad", name: "Read");
    }
}
