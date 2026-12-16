using System.Linq;
using Geex.Extensions.Authentication;

namespace Geex.Extensions.Identity;

internal static class UserVisibility
{
    internal static IQueryable<IUser> VisibleUsers(this IUnitOfWork uow, ICurrentUser actor)
        => actor.IsSuperAdmin ? uow.Query<IUser>() : uow.Query<IUser>().Where(x => x.Id != GeexConstants.SuperAdminId);

    internal static IUser FindVisibleUser(this IUnitOfWork uow, ICurrentUser actor, string userId)
        => uow.VisibleUsers(actor).SingleOrDefault(x => x.Id == userId)
            ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户不存在或不可访问.");
}
