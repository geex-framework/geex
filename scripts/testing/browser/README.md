# Geex 浏览器集成回归

[用例](browser.test.mjs)从受保护的业务地址进入内置登录页. Chromium 访问本机 HTTPS 宿主, 经 OpenIddict/GraphQL/订阅读写真实 MongoDB 和 Redis. 不同账号使用独立浏览器上下文. 同一用户跨页签操作时才共享上下文.

- 未装配多租户的宿主使用独立数据库和 Redis 库. `module discovery failure` 验证首次读取失败后重试原链接. `without the multi-tenant module` 和 `single-tenant` 场景覆盖匿名模块列表/历史 Cookie/旧深链/登录注册/找回密码/关联账号/租户路由和授权预览. 在该宿主上, 找回密码页使用未配置凭据的短信服务, 检查短信不可用提示. 保存角色授权后回读整组规则, 包括历史租户授权的清除结果.
- 登录场景核对业务参数/记住登录/租户选择/换号和刷新后的数据归属. 自动授权场景还会核对仅本页签的会话能否续接, 以及首次确认租户时断网后能否刷新恢复页并重试原业务链接.
- 短信找回从租户派车链接进入, 读取测试宿主的虚拟短信后重设密码. 核对另一实例的旧会话失效/新密码回跳和派车消息, 再用原密码登录同手机号的宿主账号. 输入验证码的上下文保留脱敏快照和请求记录, 关闭截图.
- 个人中心场景核对审批收藏的归属/链接/取消. 撤销当前会话时, 还会核对取消确认后的原会话和撤销成功后新页签的登录要求.
- 消息场景核对更正后发送/按收件人撤回/跨页选择/下载的工作簿/读回的回执. 收件人勾选后若先收到实时重发, 测试核对只有未变的投递仍被选中. 对已读和撤回的冲突, 测试在提交前安排真实重发, 核对整批保留/重新选择及最终结果. 后页故障场景在浏览器中断一次刷新期间的后页请求.
- 人工发送时, 管理员删除两名已选收件人中的一人. 测试核对整批拒发和收件人变化提示, 暂不刷新后保留选择且再次点击仅复核. 确认刷新后, 发送人从更新的候选中重选有效账号, 收件人刷新后核对唯一投递和已读回执.
- 编辑场景核对两个页签分别修改的字段. 选择保留草稿后, 测试会在再次保存前后分别查询服务端.
- 审批场景从两名审核人的收件箱打开同一单据, 核对进展/完成通知和刷新后的审批意见. 多人征询场景核对部分回复时的审批限制, 并从办结单据读回每个部门的原问题和答复.
- [独立发起](../../../framework_modules/Geex.Extensions.ApprovalFlows/README.md#独立审批的发起与重试)场景从向导上传温度记录, 首次创建请求到达真实服务后仅丢弃该次响应. 核对输入已锁定且附件链接仍可见. 同窗重试时比对两次请求的全部参数, 核对申请号和待办, 再从审批人重进后的附件链接读回文件内容.
- 审批事项列表按服务端分页. 收货员从指定审批人的待办范围进入, 将同区域另一审批人的盘点单作为对照. 先核对名称草稿和已生效筛选对跨页选择的影响, 再核对新增申请后的下载内容和重新进入时的筛选结果.
- [审批转交](approvals.mjs)由替岗员工接手后提交, 末级驳回再重审. 从办结记录分别核对本次意见和被替代的历史意见. [审批人停用](handover.mjs)后验证原会话和旧附件链接被拒, 复岗后重新登录核对原待办和附件.
- [退款和扣款核对](payments.mjs)从原交易发起, 覆盖已受理但回执丢失/两名收银员先后退款/关闭后收到迟到扣款. 实时余额更新与漏收更新后的冲突分别核对, 重进后查询申请号/退款记录和可退余额. 迟到扣款由复核员取消确认后再决定. 支付渠道由宿主控制.
- [备份](backups.mjs)由管理员发起. 只读账号断线重连后下载该任务的归档, 在临时库中恢复账号集合并核对操作员 ID. 管理员清理后双方核对过期状态和旧链接的 404.
- [成员调动](permissions.mjs)在两个独立服务进程中使用真实登录会话和 GraphQL. 先取得预览, 再由宿主收回权限. 分别核对撤权和恢复上限后的拒绝结果, 租户重新授权后核对两边的成员名单.
- [租户启停](tenants.mjs)在停用确认期间由另一实例增加组织, 并更改租户名称. 核对冲突后保留旧预览/接受刷新后的新名称和影响范围/启用前中英文标题. 停用和恢复后检查原会话, 重新登录查回原组织和新增组织.
- [组织删除](organization.mjs)在确认期间新增下级. 旧确认返回 409 后从另一实例核对全部组织, 刷新后同选父子组织, 确认去重范围并删除. 重进后核对编码前缀相近的另一个仓库仍在.
- [员工导入](import-users.mjs)在 XLSX 预检后用同编码替换部门, 核对整批拒绝/重新预检/管理员读回两人的角色和归属/两个新账号登录.
- [组织改名](organization.mjs)分别中断保存和保存后的用户缓存请求. 前者核对错误提示/草稿和重进后的原名. 后者核对成功提示和可重试的缓存警告, 重试时分别注入组织缓存 GraphQL 错误和当前用户回读 HTTP 503. 每次故障后均从原入口继续刷新. 记录全过程的通知以捕获短暂的通用请求错误. 恢复后核对仅提交一次/成员筛选和另一进程中的本人资料.
- [验证码](captcha.mjs)验证全局策略/租户覆盖/恢复继承和收件箱回跳. 在登录页及账号关联页中断策略读取, 检查等待期间禁止提交及失败后的图片码要求.
- [微信身份](wechat.mjs)使用受控的微信授权码. 首次关联/再次登录/解除关联后, 分别检查原业务页/原会话失效/再次扫码需要关联.

[宿主](host/BrowserHost.cs)复用 Geex.Tests 服务, 提供独立客户端/测试账号和页面入口. [测试应用](app.ts)装配 Geex 库与 Schematics 的实际页面/路由/字典. 路由启用同地址重新加载, 使列表的刷新按钮能重新读取当前筛选范围. ST 默认使用服务端分页, 未读消息页显式选择本地分页. [构建脚本](build.mjs)使用模板的生成操作/Angular JIT 转换和应用侧 PageInfo 片段. 枚举由运行中的宿主按自身 Schema 导出. 测试壳提供导航/共享模块/公共词条, 省略依赖业务主题的外部样式. 该回归只验证接入的行为. 应用 AOT 编译/完整主题/视觉验收和外部身份提供方需在对应项目另验.

## 从仓库根运行

使用 PowerShell 7.3 或更新版本/Node.js 24/.NET 10 SDK/pnpm 10.14 和本地 Docker Compose. 备份用例需要在 PATH 中提供 MongoDB Database Tools 的 `mongodump`/`mongorestore`/`mongoexport`. 首次安装依赖和浏览器时执行以下命令.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
pnpm --dir frontend_libs install --frozen-lockfile
pnpm --dir scripts/testing/browser install --frozen-lockfile --ignore-scripts
pnpm --dir scripts/testing/browser exec playwright install chromium
```

以下命令会构建工作区的库并写入各包的 `dist`. 先核实 [Angular 构建约定](../../../frontend_libs/AGENTS.md#定位源文件)和当前工作区占用. 若使用同一版单独构建的库, 可跳过这一步, 将 `GEEX_BROWSER_PACKAGES` 设为其公共父目录的绝对路径. 其中每个包使用 `geex-angular/package.json` 等相对路径. 可用 `GEEX_BROWSER_MODULES` 指定对应锁文件安装的依赖目录, 默认使用 `frontend_libs/geex-angular/node_modules`.

```powershell
pnpm --dir frontend_libs -r --workspace-concurrency=2 run build
```

单独验证[页签图标](tab-icons.test.mjs)时, 构建工作区的 `geex-angular` 后运行以下命令即可. Chromium 在最小页签结构中加载该库的管理端主题和实际图标, 对比悬停前后图形的四条边. 此用例无需启动服务.

```powershell
node --test scripts/testing/browser/tab-icons.test.mjs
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

[运行脚本](run.ps1)每次分配独立 Compose 项目和两个回环端口, 使用 [临时数据库](../services.compose.yaml). 启动前先检查 Docker 上下文/已有项目和资源. 本地需已有 `mongo:6.0.25` 和 `redis:7.2.4-alpine3.19`, 或用 `GEEX_BROWSER_MONGO_IMAGE` 和 `GEEX_BROWSER_REDIS_IMAGE` 指向相同版本的本地镜像.

```powershell
docker context show
docker compose ls
docker ps -a
docker network ls
docker volume ls
pwsh -NoProfile -File scripts/testing/browser/run.ps1 -ResultsDirectory "$run/runner/chromium"
```

- 每次调用使用新的结果目录. 首个进程生成随机数据库名/临时登录凭据和本机证书, 并拒绝使用非空的 Redis 库. 跨实例用例启动第二个进程, 复用同一轮的数据和缓存. 退出时[共用脚本](../with-test-services.ps1)只回收本次创建的服务和网络. 若中途强制终止, 按 `compose.json` 和 `containers.txt` 核对名称/容器 ID/网络及进程占用后处理.
- 单独复验时, 可在运行命令后加 `-TestNamePattern 'downloaded workbook'` 按用例标题筛选. 结果目录仍需使用新路径. 没有匹配的场景时脚本报错退出.
- 默认使用 Chromium 和 1366x900 视口. 桌面验收可指定 `-Browser webkit -Viewport 1280x720`. 浏览器还可选 `chrome`/`msedge`/`firefox`, 1080p 使用 `1920x1080`. Chrome/Edge 使用本机安装的渠道, Firefox/WebKit 使用与项目 Playwright 匹配的引擎. 每种组合分别指定空的结果目录.
- 当用例需要刷新回读时, `reload(page)` 等待当前页的 GraphQL 请求完成后调用浏览器的 `location.reload()`, 以保留历史状态. 在同一页再次打开链接使用 `revisit(page, url)`. 业务成功仍由用例核对回读值.
- 每个上下文的 `diagnostics.json` 记录浏览器版本/视口/控制台错误数/未捕获异常数/失败请求数/HTTP 错误和 Trace 摘要. 故障用例用 `failRequest(route, response)` 标记当次注入的请求. 真实 HTTP 5xx 会导致用例失败, 包括模拟故障结束后重试收到的 5xx. 结合操作记录核对其余错误是否符合业务预期.
- 从结果目录查看 `result.log` 和 `browser.xml`. 未读消息和审批事项的跨页选择用例分别在 `trace/inbox.xlsx` 和 `trace/approvals.xlsx` 保留浏览器实际下载的工作簿. 未处理的页面异常和 Angular 运行时错误都会使测试失败. 若连续触发 Angular 错误, 测试会关闭出错的页面以保留记录.
- `trace/context-*/test.txt` 对应用例标题. 结果核对覆盖每条用例的 JUnit 记录和操作文件, 同一场景可有多个浏览器上下文. 在本机用 `pnpm --dir scripts/testing/browser exec playwright show-trace <trace.zip 的绝对路径>` 检查操作/页面快照/网络. 导出时遮盖测试密码/令牌/认证正文和会话标头, 移除下载的数据库归档正文. 仍按[证据规范](../../../docs/Geex项目AI测试硬性规范.md)保管本机文件, 分享前复核内容.
