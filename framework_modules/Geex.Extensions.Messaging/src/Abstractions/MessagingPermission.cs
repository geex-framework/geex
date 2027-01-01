namespace Geex.Extensions.Messaging;

public class MessagingPermission : AppPermission<MessagingPermission>
{
    public MessagingPermission(string value) : base($"messaging_{value}") { }

    internal MessagingPermission(string name, string value) : base(name, value) { }

    public static MessagingPermission Manage { get; } = new("admin_manageMessages");
}
