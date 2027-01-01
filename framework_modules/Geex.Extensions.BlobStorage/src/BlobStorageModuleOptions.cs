namespace Geex.Extensions.BlobStorage
{
    public class BlobStorageModuleOptions : GeexModuleOptions
    {
        /// <summary>
        /// File download path, default is "/download",
        /// </summary>
        public string FileDownloadPath { get; set; } = "/download";
        /// <summary>临时下载存储根目录. 每个数据库使用独立子目录.</summary>
        public string CacheStoragePath { get; set; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Geex.BlobStorage");

        /// <summary>
        /// Local system storage path, default is "./App_Data/BlobStorageFiles"(relative to entry execution)
        /// </summary>
        public string FileSystemStoragePath { get; set; } = $"{GeexConstants.AppDataPath}/BlobStorageFiles";
    }
}
