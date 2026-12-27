using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.BlobStorage.Core.Entities;
using Geex.Extensions.BlobStorage.Requests;
using Geex.Requests;
using MediatX;
using MongoDB.Driver;
using MongoDB.Entities.Utilities;

namespace Geex.Extensions.BlobStorage.Core.Handlers
{
    public class BlobObjectHandler :
        ICommonHandler<IBlobObject, BlobObject>,
        IRequestHandler<CreateBlobObjectRequest, IBlobObject>,
        IRequestHandler<DeleteBlobObjectRequest>
    {
        public BlobObjectHandler(IUnitOfWork uow)
        {
            Uow = uow;
        }

        public IUnitOfWork Uow { get; }

        public virtual async Task<IBlobObject> Handle(CreateBlobObjectRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Uow.Create(request);
        }

        public virtual Task<IQueryable<IBlobObject>> Handle(QueryRequest<IBlobObject> request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var blobs = Uow.Query<BlobObject>().Where(x => x.UploadPending != true);
            // 回收站排除：先取回收中的 id 集，再用 !ids.Contains 过滤（Geex 已验证翻译模式，同 ApprovalBlobQueryFence）；
            // 不直接用 x.Recycled != true —— Geex $expr 对空值/布尔不等价翻译不可靠（12-26 实证）。
            var recycledIds = Uow.DbContext.Collection<BlobObject>()
                .Find(Builders<BlobObject>.Filter.Eq(x => x.Recycled, true))
                .Project(x => x.Id)
                .ToList();
            if (recycledIds.Count > 0)
            {
                blobs = blobs.Where(x => !recycledIds.Contains(x.Id));
            }
            if (request.Filter != null)
            {
                blobs = blobs.Where((Expression<Func<BlobObject, bool>>)request.Filter.CastParamType<BlobObject>());
            }
            return Task.FromResult<IQueryable<IBlobObject>>(blobs);
        }

        public virtual async Task Handle(DeleteBlobObjectRequest request, CancellationToken cancellationToken)
        {
            var blobObjects = Uow.Query<BlobObject>().Where(x => request.Ids.Contains(x.Id)).ToList();

            foreach (var blobObject in blobObjects)
            {
                await blobObject.DeleteAsync(cancellationToken);
            }
        }
    }
}
