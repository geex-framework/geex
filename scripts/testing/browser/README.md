# Geex 浏览器集成回归

[用例](browser.test.mjs)从受保护的业务地址进入内置登录页. Chromium 访问本机 HTTPS 宿主, 经 OpenIddict/GraphQL/订阅读写真实 MongoDB 和 Redis. 不同账号使用独立浏览器上下文. 同一用户跨页签操作时才共享上下文.

- 登录场景核对业务参数/记住登录/租户选择/换号和刷新后的数据归属. 自动授权场景还会核对仅本页签的会话能否续接, 以及首次确认租户时断网后能否刷新恢复页并重试原业务链接.
- 个人中心场景核对审批收藏的归属/链接/取消. 撤销当前会话时, 还会核对取消确认后的原会话和撤销成功后新页签的登录要求.
- 消息场景核对更正后发送/按收件人撤回/跨页选择/下载的工作簿/读回的回执. 收件人勾选后若先收到实时重发, 测试核对只有未变的投递仍被选中. 对已读和撤回的冲突, 测试在提交前安排真实重发, 核对整批保留/重新选择及最终结果. 后页故障场景在浏览器中断一次刷新期间的后页请求.
- 编辑场景核对两个页签分别修改的字段. 选择保留草稿后, 测试会在再次保存前后分别查询服务端.
- 审批场景从两名审核人的收件箱打开同一单据, 核对进展/完成通知和刷新后的审批意见. 多人征询场景核对部分回复时的审批限制, 并从办结单据读回每个部门的原问题和答复.
- [独立发起](../../../framework_modules/Geex.Extensions.ApprovalFlows/README.md#独立审批的发起与重试)场景从向导上传温度记录, 首次创建请求到达真实服务后仅丢弃该次响应. 同窗重试后核对申请号和待办, 再从审批人重进后的附件链接读回文件内容.
- 审批事项列表按服务端分页. 收货员从指定审批人的待办范围进入, 将同区域另一审批人的盘点单作为对照. 先核对名称草稿和已生效筛选对跨页选择的影响, 再核对新增申请后的下载内容和重新进入时的筛选结果.

[宿主](host/BrowserHost.cs)复用 Geex.Tests 服务, 提供独立客户端/测试账号和页面入口. [测试应用](app.ts)装配 Geex 库与 Schematics 的实际页面/路由/字典. 路由启用同地址重新加载, 使列表的刷新按钮能重新读取当前筛选范围. ST 默认使用服务端分页, 未读消息页显式选择本地分页. [构建脚本](build.mjs)使用模板的生成操作/Angular JIT 转换和应用侧 PageInfo 片段. 枚举由运行中的宿主按自身 Schema 导出. 测试壳提供导航/共享模块/公共词条, 省略依赖业务主题的外部样式. 该回归只验证接入的行为. 应用 AOT 编译/完整主题/视觉验收和外部身份提供方需在对应项目另验.

## 从仓库根运行

运行脚本使用 PowerShell 7.3 或更新版本及支持 `AsyncDisposableStack` 的 Node.js 24. 参考环境为 .NET 10 SDK, pnpm 10.14 和本地 Docker Compose. 首次安装依赖和浏览器时执行以下命令.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
pnpm --dir frontend_libs install --frozen-lockfile
pnpm --dir scripts/testing/browser install --frozen-lockfile --ignore-scripts
pnpm --dir scripts/testing/browser exec playwright install chromium
```

以下命令会构建工作区的库并写入各包的 `dist`. 先核实 [Angular 构建约定](../../../frontend_libs/AGENTS.md#定位源文件)和当前工作区占用. 若使用同一版单独构建的库, 可跳过这一步, 将 `GEEX_BROWSER_PACKAGES` 设为其公共父目录的绝对路径. 其中每个包使用 `geex-angular/package.json` 等相对路径. 可用 `GEEX_BROWSER_MODULES` 指定对应锁文件安装的依赖目录, 默认使用 `frontend_libs/geex-angular/node_modules`.

```powershell
$targets = @('authentication','authorization','captcha','approval-flows','blob-storage') |
    ForEach-Object { '--filter'; "@geexcode/geex-extensions-$_..." }
pnpm --dir frontend_libs @targets run build
```

新建本轮输出目录并构建宿主和页面. 两个构建都成功后再运行. 测试宿主从输出目录读取自身的 appsettings 文件. 运行前清除当前进程继承的业务宿主配置覆盖项.

```powershell
$run = (New-Item -ItemType Directory -Path ('.test-evidence/browser-' + [guid]::NewGuid().ToString('N'))).FullName
dotnet build scripts/testing/browser/host/Geex.BrowserHost.csproj -c Release --artifacts-path "$run/build"
$env:GEEX_BROWSER_HOST = "$run/build/bin/Geex.BrowserHost/release/Geex.BrowserHost.dll"
$env:GEEX_BROWSER_OUTPUT = "$run/app"
node scripts/testing/browser/build.mjs
```

## 数据隔离和结果

[运行脚本](run.ps1)每次分配独立 Compose 项目和两个回环端口, 使用 [临时数据库](compose.yaml). 启动前先检查 Docker 上下文/已有项目和资源. 本地需已有 `mongo:6.0.25` 和 `redis:7.2.4-alpine3.19`, 或用 `GEEX_BROWSER_MONGO_IMAGE` 和 `GEEX_BROWSER_REDIS_IMAGE` 指向相同版本的本地镜像.

```powershell
docker context show
docker compose ls
docker ps -a
docker network ls
docker volume ls
pwsh -NoProfile -File scripts/testing/browser/run.ps1 -ResultsDirectory "$run/runner/chromium"
```

- 每次调用使用新的结果目录. 宿主生成随机数据库名/临时登录凭据和本机证书, 并拒绝使用非空的 Redis 库. 退出时脚本只回收本次创建的服务和网络. 若中途强制终止, 按 `compose.json` 和 `containers.txt` 核对名称/容器 ID/网络及进程占用后处理.
- 单独复验时, 可在运行命令后加 `-TestNamePattern 'downloaded workbook'` 按用例标题筛选. 结果目录仍需使用新路径. 没有匹配的场景时脚本报错退出.
- 从结果目录查看 `result.log` 和 `browser.xml`. 未读消息和审批事项的跨页选择用例分别在 `trace/inbox.xlsx` 和 `trace/approvals.xlsx` 保留浏览器实际下载的工作簿. 未处理的页面异常和 Angular 运行时错误都会使测试失败. 若连续触发 Angular 错误, 测试会关闭出错的页面以保留记录.
- `trace/context-*/test.txt` 对应用例标题. 在本机用 `pnpm --dir scripts/testing/browser exec playwright show-trace <trace.zip 的绝对路径>` 检查操作/页面快照/网络. 导出的 Trace 会遮盖测试密码/令牌/认证正文和会话标头. 仍按[证据规范](../../../docs/Geex项目AI测试硬性规范.md)保管本机文件, 分享前复核内容.
