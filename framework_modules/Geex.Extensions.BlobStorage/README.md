# BlobStorage

BlobStorage 提供 Db/FileSystem/Cache 内容存储及 Blob 资源创建/查询/删除. 前端附件流程通过 `@geexcode/geex-extensions-blob-storage` 的 `attachBlob(storage, content, fileName, storageType?)` 查找可复用资源.

## 附加附件

表单上传 widget 和独立上传组件的默认附件流程使用 `attachBlob`. 对 Db/FileSystem, 以下五项全部相同且未过期时直接返回已有 Blob 的 ID/URL, 不发送上传请求:

1. 附件文件名.
2. 实际待上传内容的 MD5.
3. 实际待上传内容的大小.
4. MIME, 去除首尾空格并统一小写.
5. 存储类型.

查询按文件名/MD5/大小/存储类型筛选, 分页检查候选记录的 MIME 和过期时间. 复用保留已有的未来 `ExpireAt`; 无过期时间的记录也可复用, 已过期或过期时间无效的记录不参与复用. 查询未命中时调用 `createBlobObject` 上传. 查询失败或结果格式不完整时向上传控件报告错误, 不自动创建替代资源.

MD5 和文件大小来自上传控件处理后的 `postFile`, 上传请求也提交这份内容, 保留原附件名称. 浏览器未提供 MIME 时使用 `application/octet-stream`, 匹配和上传使用相同值. `Cache` 每次创建独立 Blob, 保留五分钟生命周期. 调用方自定义的 widget `customRequest` 使用自身流程.

前端模块的列表查询显式使用 `no-cache` 和 `errorPolicy: none`, 创建请求也使用 `errorPolicy: none`, 避免缓存或部分错误结果被当作可用附件. 自定义 `BlobStorageModule` 工厂需要提供 list/create 能力.

附件检查不提供跨客户端的原子去重保证: 同时未命中的上传可能各自创建记录. 已有重复 Blob 不自动合并, 已存储内容损坏也不由附件查找流程自动修复.

## 创建与查询

后端 `CreateBlobObjectRequest` 每次创建新的 Blob 对象, 在调用方工作单元中处理, 不同附件按独立 ID 保存. 仅在文件发布和删除前的引用检查期间对同一内容短暂互斥. Blob 资源管理页执行普通创建.

新上传在内容写入和工作单元保存完成前保留内部 `UploadPending` 标记. 公共 Blob 查询排除写入中或写入失败的记录, 该标记不暴露到 GraphQL. 没有标记的历史记录保持可查询. 内部实体查询仍可定位未完成记录, 供 Backups 等流程清理.

调用 `await uow.Request(new CreateBlobObjectRequest { ... }, cancellationToken)` 时, 服务端应在文件写入完成后返回带内容摘要的 Blob. 外层工作单元负责保存. 若调用方需要在写入期间登记资源 ID, 则调用方可通过 `uow.Create(request)` 直接挂接, 在保存前通过 `WaitForStorageAsync()` 等待内容写完. 若放弃保存, 则调用方应释放工作单元.

若请求在打开输入流前已取消, 则创建操作应直接终止. 在读写期间, 请求处理器应将取消信号传给存储实现. 若写入失败, 则请求处理器应在返回错误前尝试清理本次未完成记录. 清理异常会记录 Blob ID, 便于维护人员用独立工作单元核对并重试. 其他 Blob 正在引用的内容保留.

### 中断恢复

FileSystem 使用小写十六进制摘要登记租约/复用文件和回收内容. 当历史租约或附件记录使用混合大小写的同一摘要时, 回收检查应保留仍有引用的文件. 升级无需改写历史摘要. 若原文件已经丢失, 管理员需从备份恢复原始内容.

当上传完成而业务未提交时, 工作单元应在最终回滚或释放后核实本次上传的归属. 若文件已交付或仍被另一条同存储类型的记录引用, 则清理程序应保留物理内容.

`BlobUploadLease` 使用附件 ID/操作标识/存储类型/摘要及必要的分块文件 ID 登记暂存归属. 占用有效期为 20 分钟, 上传期间每 5 分钟续期. 宿主启动及每 5 分钟按 `Until` 索引扫描至多 100 条过期记录. 在认领过期操作后, 恢复程序应仅移除仍匹配操作标识且 `UploadPending` 为真的记录. 若提交应答丢失, 则恢复程序应先按 ID 核对实际写入结果. 若物理清理失败, 则恢复程序应保留登记供下次重试. [恢复入口](src/Core/UploadRecovery.cs) / [操作登记](src/Core/Entities/UploadLease.cs).

升级前按 `db.BlobObject.find({UploadPending:true, UploadOperation:{$exists:false}}, {_id:1, StorageType:1, Md5:1})` 列出旧版未完成上传. 对这些记录先核实写入进程/备份关联/共享内容, 单独决定恢复或清理. 无登记的旧记录不自动回收. FileSystem 的多个实例应使用同一支持文件独占打开的存储目录.

## 下载与图片预览

默认情况下, `IBlobObject.Url` 返回配置的下载路径和 `fileId`. 任意已登录用户都可以用该 URL 下载文件. API 请求沿用宿主的认证身份. 浏览器直接打开链接或加载图片时, 下载端点也接受标准 Geex 登录签发的 Cookie. 下载地址需在该 Cookie 的发送范围内.

缺少登录身份和有效下载凭证的请求在查询文件前返回 HTTP 401. 已登录用户请求不存在的文件返回 HTTP 404. 下载响应使用 `Cache-Control: private, no-store`. `Cache` 文件从写入成功起保留 5 分钟. 请求结束不影响过期清理. 若已登录用户在缓存到期后请求该文件, 则下载入口应返回 HTTP 404. 已通过共享缓存提供过下载的部署, 切换时应清理旧下载响应.

公开生成临时文件的服务端操作可以调用 `await uow.Request(CreateBlobObjectRequest.ForTemporaryDownload(file))`. 该操作创建独立的 `Cache` 文件. 当写入成功时, 创建结果的 `url` 应带有仅对该文件有效的 `ticket`. 客户端在 5 分钟缓存期内用完整地址发起 GET, 过期后重新生成. 凭证由 ASP.NET Core Data Protection 保护. 持有地址的人在有效期内可以下载该文件, 日志和提示中应省略完整地址.

普通上传和文件回查仍返回需登录的链接. `createBlobObject` 的 GraphQL 输入沿用文件/存储类型/MD5 三个字段.

## 附件移除与资源删除

同一个多附件字段按 Blob ID 去重. 不同字段可以引用同一 Blob. 文件名相同的不同 Blob 可以共存. 需要限制同名或相同内容时, 由业务在保存时校验文件名或内容摘要与大小. 控件仅处理当前字段, 历史数据不会被批量改写.

公共上传 widget 和独立组件的普通移除默认只更新当前字段值, 解除当前业务引用. 只有 `deleteRemoteFile` 明确返回 `true` 时才调用远程删除.

`deleteBlobObject(ids: $ids)` 或 `await uow.DeleteAsync<BlobObject>(ids)` 通过资源 ID 删除附件. 服务端根据已保存的资源确定存储类型. 若任一 ID 缺失或不可见, 则服务端应拒绝整批请求. 删除被多个业务引用复用的同一 Blob 后, 这些引用都会失效. 模块不维护业务引用登记或计数, 无引用附件的清理由调用方显式执行.

不同 Blob 共享物理内容时, 删除只统计相同存储类型和 MD5 的 Blob. 当删除操作提交后, 清理程序应先检查活动租约, 再检查已提交的引用. 上传提交先发布元数据再注销租约, 交接期间至少能读到一项依据. FileSystem 在内容锁内完成检查和删除.

Db 上传和读取排除未完成或大小不符的内容. 复用时原子更新内容行的 `ReuseStamp`. 清理在检查引用前记录候选 ID 和标记. 若期间内容又被复用, 则清理应保留该行. 当最后引用已移除且标记未变时, 清理应先将该行移出可复用范围, 再按 ID 级联回收记录及二进制块. 同摘要的历史未完成文件也在清理范围内.

存量内容行缺少 `ReuseStamp` 时按空值首次认领, 无需批量回填. 升级时应先停止旧版上传和清理进程, 确保所有实例共用此协议. 异步处理使用各次调用独立租用的缓冲区.

### 删除后核账

1. 按附件 ID 核实 `BlobObject` 的删除已提交. 支持事务时, `BlobDbCleanup` 与 Db 元数据删除在同一事务中提交. 无事务的宿主先登记任务, 保存时执行元数据删除. 原资源仍存在时任务等待, 正常放弃保存会撤销对应登记.
2. 按 `BlobId` 和 `Md5` 检查 `BlobDbCleanup`. 提交回调立即尝试, `UploadRecovery` 启动及每 5 分钟按 `NextAttempt` 领取最多 100 项. 每次重新检查 `BlobUploadLease` 和同存储的现存引用. 若其他附件已复用内容, 则程序应保留可用的内容. 活跃上传由上传租约保护. 若复用方在原引用被删除后回滚, 则释放租约时按 `Operation` 登记或接续清理任务. 任务的 `BlobId` 是本次未发布的附件 ID. 重复释放保留原任务中的 `FileId` 和领取信息.
3. 核对文件集合 `FileEntity` 中对应的 `DbFile` 和 `[BINARY_CHUNKS]` 中同一 `FileId` 的块. 任务在停用候选之前保存其 ID, 用 `ReuseStamp` 识别本次停用. 若中断发生在内容行删除之后, 则恢复服务应按原 ID 继续清理块. 完成或确认内容仍被引用后移除任务. 失败不回滚元数据. 若进程在领取期间中断, 则领取期限届满后可再处理, 默认 20 分钟.

多轮未完成时核对原资源是否仍在/上传租约/任务的 `Owner` 和 `NextAttempt` 及数据库写入错误. 修复数据库可用性后观察后续扫描. 旧版删除已遗留且无任务的文件须另行按历史 ID 核账. 上线前确认应用账号可在当前数据库创建和更新 `BlobDbCleanup` 及其索引.

### 临时下载恢复

`BlobStorageModuleOptions.CacheStoragePath` 默认为系统临时目录下的 `Geex.BlobStorage`. 该目录为每个数据库分配 `db-<转义后的库名>` 子目录. 独立部署要使用各自的根目录. 当写入完成时, 服务将暂存文件原子改名为 `<BlobId>.<到期 Unix 毫秒>.geex-cache`. 到期立即拒绝读取. MongoDB TTL 清理元数据, 恢复服务在启动和每 5 分钟的扫描中清理本目录的到期文件. 文件占用或权限问题会记录日志并在后续扫描重试.

重启后要继续原下载时, 保留相同目录和 Data Protection 密钥. 多实例服务需共享文件和密钥或将请求路由到原实例. 升级前先让旧链接的 5 分钟有效期结束. 旧版系统临时目录中的无标记文件须按确有归属的旧 ID 核对, 不在新扫描范围内.

## 接入与验证

业务项目中的上传 widget/独立组件需要与公共生成模板保持一致, 并使用包含 `attachBlob` 的前端扩展包. 模板同步方式见 [Geex 模块生成工具](../../frontend_libs/geex-module-schematics/README.md).

验证入口见 [执行脚本](../../scripts/testing/test-patch-extraction.ps1). 测试实现位于 [后端测试目录](tests) 和 [前端扩展源码目录](../../frontend_libs/geex-extensions-blob-storage/src).

## 开发期检查

当管理端提交 `createBlobObject` 后, 按文件名查询 `blobObjects` 并重新下载核对字节. `writeCommands` 只统计数据库写请求. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/blob-storage) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
