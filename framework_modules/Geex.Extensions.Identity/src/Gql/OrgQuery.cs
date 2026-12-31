using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.Identity.Core.Handlers;
using Geex.Gql.Types;
using Geex.Requests;
using HotChocolate.Types;

namespace Geex.Extensions.Identity.Gql
{
    public sealed class OrgQuery : QueryExtension<OrgQuery>
    {
        protected override void Configure(IObjectTypeDescriptor<OrgQuery> descriptor)
        {
            descriptor.Field(x => x.OrgDeletionScope(default!)).Authorize(IdentityPermission.OrgPermission.Delete);
            descriptor
                .Field(x => x.Orgs())
                .UseOffsetPaging<InterfaceType<IOrg>>()
                .UseFiltering<IOrg>(x =>
                {
                    x.BindFieldsExplicitly();
                    x.Field(y => y.Name);
                    x.Field(y => y.Id);
                    x.Field(y => y.Code);
                    x.Field(y => y.OrgType);
                    x.PostFilterField(y => y.ParentOrgCode);
                    x.Field(y => y.IsArchived);
                })
            ;
            // pims 保留匿名缓存入口（e095cc3f）：方法体内未登录返回空列表，不泄露数据。
            descriptor.Field(x => x.OrgsCache()).AllowAnonymous();
            base.Configure(descriptor);
        }
        private readonly IUnitOfWork _uow;
        private readonly ICurrentUser _currentUser;

        public OrgQuery(IUnitOfWork uow, ICurrentUser currentUser)
        {
            this._uow = uow;
            this._currentUser = currentUser;
        }

        public async Task<IQueryable<IOrg>> Orgs()
        {
            var orgs = await _uow.Request(new QueryRequest<IOrg>());
            return orgs.OrderBy(x => x.Code);
        }

        /// <summary>所选组织及全部下级的去重 ID, 用于确认实际删除范围.</summary>
        public string[] OrgDeletionScope(string[] ids)
            => OrgHandler.PrepareDeletion(_uow, ids).Select(org => org.Id).ToArray();

        public async Task<IQueryable<IOrg>> OrgsCache()
        {
            if (string.IsNullOrEmpty(_currentUser.UserId))
            {
                return Enumerable.Empty<IOrg>().AsQueryable();
            }

            return await Orgs();
        }
    }
}
