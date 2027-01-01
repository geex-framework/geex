using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Geex.Extensions.Authentication;
using Geex.Extensions.BlobStorage.Core.Entities;
using Geex.Extensions.BlobStorage.Requests;
using Geex.Gql;
using Geex.Gql.Types;
using MongoDB.Driver;

namespace Geex.Extensions.BlobStorage.Gql
{
    // 不实现 IHasDeleteMutation<BlobObject>：V11 GeexTypeInterceptor.ProcessDeleteMutations 会劫持
    // deleteBlobObject 字段（清空参数并覆盖 Resolver 为 ids 直删），本类保留 pims 的
    // deleteBlobObject(request) 契约，经 MediatR 管道执行宿主应用的引用扫描围栏。
    public sealed class BlobObjectMutation : MutationExtension<BlobObjectMutation>
    {
        private readonly IUnitOfWork _uow;
        private readonly ICurrentUser _currentUser;

        public BlobObjectMutation(IUnitOfWork uow, ICurrentUser currentUser)
        {
            this._uow = uow;
            this._currentUser = currentUser;
        }

        /// <summary>
        /// 创建BlobObject
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        public Task<IBlobObject> CreateBlobObject(CreateBlobObjectRequest request, CancellationToken cancellationToken)
            => _uow.Request(request, cancellationToken);

        /// <summary>
        /// 删除BlobObject
        /// </summary>
        /// <param name="request"></param>
        /// <returns></returns>
        public async Task<bool> DeleteBlobObject(
            DeleteBlobObjectRequest request)
        {
            // GraphQL 硬删除入口强制引用扫描（由宿主应用注册的围栏执行，如 PIMS 的 BlobReferenceGuardFence）；
            // 客户端传入值不生效。业务内部清理（换附件删除旧文件等）走 IUnitOfWork.Request，不受此约束。
            request.CheckReferences = true;
            await _uow.Request(request);
            return true;
        }

        /// <summary>
        /// 移入回收站（软删除）：常规查询与下载立即不可见，可恢复；彻底删除走 PurgeRecycledBlobObjects。
        /// </summary>
        public async Task<bool> RecycleBlobObjects(List<string> ids)
        {
            var now = DateTimeOffset.UtcNow;
            await _uow.DbContext.Collection<BlobObject>().UpdateManyAsync(
                x => ids.Contains(x.Id) && x.Recycled != true,
                Builders<BlobObject>.Update.Set(x => x.Recycled, true).Set(x => x.RecycledOn, now).Set(x => x.RecycledBy, _currentUser.UserId));
            return true;
        }

        /// <summary>
        /// 从回收站恢复：文件重新对常规查询与下载可见。
        /// </summary>
        public async Task<bool> RestoreRecycledBlobObjects(List<string> ids)
        {
            await _uow.DbContext.Collection<BlobObject>().UpdateManyAsync(
                x => ids.Contains(x.Id) && x.Recycled == true,
                Builders<BlobObject>.Update.Set(x => x.Recycled, (bool?)null).Set(x => x.RecycledOn, (DateTimeOffset?)null).Set(x => x.RecycledBy, (string?)null));
            return true;
        }

        /// <summary>
        /// 彻底删除回收站中的文件（物理删除并清理存储）；置 CheckReferences 由宿主应用引用扫描围栏兜底拦截仍被引用的文件。
        /// 实际存储清理由 BlobObjectHandler 逐实体调用 V11 BlobObject.DeleteAsync 完成（按各自 StorageType 清理，无需在此指定存储类型）。
        /// </summary>
        public async Task<bool> PurgeRecycledBlobObjects(List<string> ids)
        {
            var recycled = _uow.DbContext.Collection<BlobObject>()
                .Find(x => ids.Contains(x.Id) && x.Recycled == true).ToList();
            if (recycled.Any())
            {
                await _uow.Request(new DeleteBlobObjectRequest
                {
                    Ids = recycled.Select(x => x.Id).ToList(),
                    CheckReferences = true,
                });
            }
            return true;
        }
    }
}
