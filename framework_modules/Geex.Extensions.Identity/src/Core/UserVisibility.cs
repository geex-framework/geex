using System.Linq;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Entities;

namespace Geex.Extensions.Identity;

internal static class UserVisibility
{
    internal static IQueryable<User> VisibleUsers(this IUnitOfWork uow, ICurrentUser actor)
        => actor.IsSuperAdmin ? uow.Query<User>() : uow.Query<User>().Where(x => x.Id != GeexConstants.SuperAdminId);

    internal static User FindVisibleUser(this IUnitOfWork uow, ICurrentUser actor, string userId)
        => uow.VisibleUsers(actor).SingleOrDefault(x => x.Id == userId)
            ?? throw new BusinessException(GeexExceptionType.ValidationFailed, message: "用户不存在或不可访问.");
}
