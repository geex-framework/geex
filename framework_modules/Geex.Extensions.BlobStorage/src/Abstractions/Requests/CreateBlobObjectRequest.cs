
using HotChocolate.Types;
using MediatX;

namespace Geex.Extensions.BlobStorage.Requests
{
    public record CreateBlobObjectRequest : IRequest<IBlobObject>
    {
        /// <summary>仅调用方拿到有效期与缓存文件一致的下载链接.</summary>
        public static CreateBlobObjectRequest ForTemporaryDownload(IFile file) =>
            new() { File = file, StorageType = BlobStorageType.Cache, IssueDownloadTicket = true };

        internal bool IssueDownloadTicket { get; private init; }
        public IFile File { get; set; }
        public BlobStorageType StorageType { get; set; }
        /// <summary>
        /// can pass null, will be calculated
        /// </summary>
        public string? Md5 { get; set; }
    }
}
