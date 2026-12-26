using System.Collections.Generic;

using MediatX;

namespace Geex.Extensions.BlobStorage.Requests
{
    public record DeleteBlobObjectRequest : IRequest
    {
        public List<string> Ids { get; set; }
        public BlobStorageType StorageType { get; set; }

        /// <summary>
        /// 为 true 时要求宿主应用执行引用扫描（经 IPipelineBehavior 围栏）：被业务数据引用的文件拒绝删除。
        /// 仅文件管理等用户主动删除入口应置 true；业务内部清理流程（如换附件后删除旧文件）保持默认 false，
        /// 否则实体引用更新尚未落库时会误拦合法清理。
        /// </summary>
        public bool CheckReferences { get; set; }
    }
}
