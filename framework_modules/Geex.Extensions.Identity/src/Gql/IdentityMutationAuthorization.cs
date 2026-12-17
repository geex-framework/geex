using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Requests;

namespace Geex.Extensions.Identity.Gql;

internal static class IdentityMutationAuthorization
{
    public static Task RequireAssignmentPermissions(this IUnitOfWork work, ImportUsersRequest request)
        => work.RequireAssignmentPermissions(request.Rows?.Any(row => row?.RoleCodes?.Count > 0) == true,
            request.Rows?.Any(row => row?.OrgCodes?.Count > 0) == true);

    public static async Task RequireAssignmentPermissions(this IUnitOfWork work, bool roles, bool organizations)
    {
        if (roles) await work.RequirePermission(IdentityPermission.UserPermission.AssignRoles);
        if (organizations) await work.RequirePermission(IdentityPermission.UserPermission.AssignOrgs);
    }
}
