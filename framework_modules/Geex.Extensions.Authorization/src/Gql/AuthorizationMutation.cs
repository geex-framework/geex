using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Authorization.Gql.Types;
using Geex.Extensions.Authorization.Requests;
using Geex.Gql.Types;
using HotChocolate.Types;

namespace Geex.Extensions.Authorization.Gql
{
    public sealed class AuthorizationMutation : MutationExtension<AuthorizationMutation>
    {
        private readonly IUnitOfWork _uow;

        public AuthorizationMutation(IUnitOfWork uow)
        {
            _uow = uow;
        }
        protected override void Configure(IObjectTypeDescriptor<AuthorizationMutation> descriptor)
        {
            descriptor.Field(x=>x.Authorize(default)).Authorize(AuthorizationPermission.Authorize);
            base.Configure(descriptor);
        }

        public async Task<bool> Authorize(
            AuthorizeRequest request)
        {
            // Tenant initialization can also grant a newly attached role before its first save.
            // Resolve externally supplied subject IDs here through the caller's normal data filters.
            var visible = request.AuthorizeTargetType == AuthorizeTargetType.Role
                ? _uow.Query<IAuthRole>().Any(x => x.Id == request.Target)
                : request.AuthorizeTargetType == AuthorizeTargetType.User
                    && (request.Target != GeexConstants.SuperAdminId || _uow.GetCurrentUser()?.IsSuperAdmin == true)
                    && _uow.Query<IAuthUser>().Any(x => x.Id == request.Target);
            if (!visible)
                throw new BusinessException(GeexExceptionType.ValidationFailed, message: "授权对象不存在或不可访问.");
            await _uow.Request(request);
            return true;
        }
    }
}
