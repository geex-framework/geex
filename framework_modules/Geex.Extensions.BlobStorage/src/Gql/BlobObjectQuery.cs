using System.Linq;
using System.Threading.Tasks;
using Geex.Extensions.BlobStorage.Core.Entities;
using Geex.Gql.Types;
using Geex.Requests;
using HotChocolate.Types;
using MongoDB.Driver;

namespace Geex.Extensions.BlobStorage.Gql
{
    public sealed class BlobObjectQuery : QueryExtension<BlobObjectQuery>
    {

        protected override void Configure(IObjectTypeDescriptor<BlobObjectQuery> descriptor)
        {
            descriptor.Field(x => x.BlobObjects())
            .UseOffsetPaging<InterfaceType<IBlobObject>>()
            .UseFiltering<IBlobObject>(x =>
            {
                x.BindFieldsExplicitly();
                x.Field(y => y.Id);
                x.Field(y => y.Md5);
                x.Field(y => y.MimeType);
                x.Field(y => y.StorageType);
                x.Field(y => y.FileSize);
                x.Field(y => y.FileName);
            })
            ;
            descriptor.Field(x => x.RecycledBlobObjects())
                .UseOffsetPaging<InterfaceType<IBlobObject>>();
            base.Configure(descriptor);
        }
        private readonly IUnitOfWork _uow;

        public BlobObjectQuery(IUnitOfWork uow)
        {
            this._uow = uow;
        }


        /// <summary>
        /// 列表获取BlobObject
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public async Task<IQueryable<IBlobObject>> BlobObjects()
        {
            var result = await _uow.Request(new QueryRequest<IBlobObject>());
            return result;
        }

        /// <summary>
        /// 回收站：已软删除（RecycledOn 非空）的文件。常规 blobObjects 查询已排除回收站，此处驱动级直查。
        /// </summary>
        public IQueryable<IBlobObject> RecycledBlobObjects()
        {
            var list = _uow.DbContext.Collection<BlobObject>()
                .Find(x => x.RecycledOn != null)
                .ToList()
                .OrderByDescending(x => x.RecycledOn);
            return list.Cast<IBlobObject>().AsQueryable();
        }

    }
}
