using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;
using Geex.Extensions.Identity.Requests;

namespace Geex.Extensions.Identity;

internal static class IdentityEdits
{
    internal static async Task<IUser> EditVisibleUserAsync(this IUnitOfWork work, ICurrentUser actor,
        EditUserRequest request, CancellationToken cancellation = default)
    {
        if (work.DbContext.SupportTransaction && !work.DbContext.Session.IsInTransaction)
            work.DbContext.Session.StartTransaction();
        var user = work.FindVisibleUser(actor, request.Id);
        await user.EditAsync(request, cancellation);
        return user;
    }

    internal static async Task<IOrg> UpdateOrgAsync(this IUnitOfWork work, UpdateOrgRequest request,
        CancellationToken cancellation = default)
    {
        var org = await work.Query<Org>().OneAsync(request.Id, cancellationToken: cancellation)
            ?? throw new BusinessException(GeexExceptionType.NotFound);
        org.UpdateOrg(request);
        return org;
    }
}
