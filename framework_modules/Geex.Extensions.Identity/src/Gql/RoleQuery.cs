using System.Linq;
using Geex.Extensions.Authentication;
using Geex.Gql.Types;
using Geex.Extensions.Identity.Core.Entities;
using HotChocolate.Types;

namespace Geex.Extensions.Identity.Gql
{
    public sealed class RoleQuery : QueryExtension<RoleQuery>
    {
        private readonly IUnitOfWork _uow;
        private readonly ICurrentUser _currentUser;

        public RoleQuery(IUnitOfWork uow, ICurrentUser currentUser)
        {
            this._uow = uow;
            this._currentUser = currentUser;
        }

        protected override void Configure(IObjectTypeDescriptor<RoleQuery> descriptor)
        {
            descriptor.Field(x => x.Roles())
            .UseOffsetPaging<InterfaceType<IRole>>()
            .UseFiltering<IRole>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Name);
                x.Field(y => y.Code);
                x.Field(y => y.Id);
                x.Field(y => y.Users);
            });
            base.Configure(descriptor);
        }

        public IQueryable<IRole> Roles() => _uow.Query<Role>();

        public IQueryable<IRole> RolesCache() => string.IsNullOrEmpty(_currentUser.UserId)
            ? Enumerable.Empty<IRole>().AsQueryable()
            : Roles();
    }
}
