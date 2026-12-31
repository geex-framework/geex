# 采购订单端到端回归

此夹具只向隔离的未替换命名空间的 Geex.TemplateGenerator 副本写入业务模块. 使用与被验收候选一致的 Geex 源码和 npm 依赖. 在模板 server/geex 放置该候选框架, 按模板说明配置独立的 MongoDB/Redis/文件目录/身份服务和浏览器上下文. 宿主会写入用户/供应商/订单/附件, 仅在本机隔离库执行.

## 重建

在 Geex 仓库根安装 frontend_libs 工作区依赖. 将下列路径指向独立的模板副本, 该副本需要保留 server/GeexOrgGeex.Core 和 client/admin/ClientApp.

[setup.mjs](setup.mjs) 分两次运行. `init` 和 `append` 使用同一个隔离模板, 每次都传入该阶段开始前导出的完整服务端 SDL. 每轮回归从新的隔离环境开始.

### 初始化供应商与采购订单

从尚未添加这两个模块的模板宿主导出 SDL, 将 `$schema` 指向其绝对路径. [生成器](../../../../frontend_libs/geex-module-schematics/README.md#生成业务模块和追加字段) 依次处理 `suppliers.json` 和 `purchasing.json`. 夹具随后为采购订单增加状态/明细/附件/权限与动作.

初始化时, 生成页只提交已登记的标量字段. 明细是自定义输入, 此阶段的 `CreatePurchaseOrderRequest.lines` 为 `[PurchaseLineInput!]`. [SetDetails](domain/PurchaseOrder.Operations.cs) 仍拒绝缺少明细或传入空数组的请求, 并要求数量和单价均大于零.

```powershell
$fixture = (Resolve-Path scripts/testing/fixtures/purchase-order).Path
Push-Location $isolatedTemplate
try {
  New-Item -ItemType File .geex-purchase-fixture -ErrorAction Stop
  node "$fixture/setup.mjs" init $schema
  if ($LASTEXITCODE) { throw '生成失败' }
  dotnet build server/GeexOrgGeex.Server/GeexOrgGeex.Server.csproj -c Release
  if ($LASTEXITCODE) { throw '宿主构建失败' }
} finally { Pop-Location }
```

### 追加采购备注

启动刚构建的隔离宿主, 重新导出 SDL, 将 `$purchasingSchema` 指向新文件的绝对路径后停止该宿主. 核对新文件包含 `purchaseOrder`/`purchaseOrderById`/`createPurchaseOrder`/`editPurchaseOrder` 及上述创建输入. `append` 用这份 Schema 检查原操作, 再按 `purchasing-note.json` 追加备注并验证定制代码仍在. 若 CLI 因 Schema 不匹配拒绝追加, 则核对初始化产物并从对应宿主重新导出 SDL 后重试本阶段.

```powershell
Push-Location $isolatedTemplate
try {
  node "$fixture/setup.mjs" append $purchasingSchema
  if ($LASTEXITCODE) { throw '追加备注失败' }
  dotnet build server/GeexOrgGeex.Server/GeexOrgGeex.Server.csproj -c Release
  if ($LASTEXITCODE) { throw '宿主构建失败' }
} finally { Pop-Location }
```

`append` 接入明细表单和创建参数后, 按[创建契约](domain/OrderRequests.cs)将明细设为必填. 启动刚构建的宿主, 核对最终 SDL 中 `CreatePurchaseOrderRequest.lines` 为 `[PurchaseLineInput!]!`. 将管理端的 GraphQL Code Generator 和登录回调指向对应的隔离环境. 在模板管理端完成依赖安装, 执行 `pnpm exec geex check --write` 和 `pnpm run build`. 从构建结果启动管理端, 在独立浏览器上下文登录测试管理员.

## 执行

调用方提供本机 `endpoint` (以 /graphql 结尾)/管理员请求头 `authorization`/结果记录函数 `record`. 调用方的 `loginReviewer({ username, password })` 在独立会话中完成宿主的图片验证码和 OAuth 授权码登录, 返回该会话访问 API 的完整 `Authorization` 请求头. 用例在授权前后分别登录并核对 `currentUser` 身份. 浏览器用例另需已登录的 Playwright `page`. `openReviewer` 用参数中的 username 和 password 在第二个浏览器上下文登录, 返回审批人的 Page. 两个会话均由调用方关闭. 账号口令和请求头仅在内存传递.

```js
import { verify } from "./verify.mjs";
import { verifyBrowser } from "./browser.mjs";

await verify({
  endpoint, authorization, loginReviewer, record,
  withReviewer: actors => verifyBrowser({ page, actors, openReviewer, checkpoint }),
});
```

- 对供应商的可空布尔字段 `Preferred`, 列表与导出应区分是/否/未填写. 当用户按否筛选时, 列表应保留值为 `false` 的记录.
- 当供应商缺失/明细为空/数量或单价非正/引用不存在时, 接口应拒绝创建, 列表回查应无订单.
- 当两行金额各为 1.005 时, 订单应显示合计 2.02. 附件可省略.
- 当打开新建页时, 页头应显示"新建采购订单".
- 采购单编辑页应在页头右侧显示返回按钮.
- 采购单编辑页应在卡片内展示供应商/明细/附件.
- 对可编辑的采购单, 固定底栏右侧应并排显示保存和取消.
- 当用户点击取消时, 编辑页应触发与页头返回相同的离开检查.
- 在采购单只读期间, 操作栏应仅保留当前用户可执行的业务操作.
- 当打开草稿或已驳回的采购单时, 页头应按"采购订单 > 编辑采购订单 > 单号"展示路径.
- 当打开待审批或已通过的采购单时, 页头应按"采购订单 > 单号"展示只读路径.
- 当表单切换为双列或单列时, 采购单号标签应对齐卡片内容左边缘, 供应商/备注/明细表应对齐右边缘. 明细表与添加按钮之间应留 8px.
- 明细表应居中显示表头.
- 当编辑明细时, 数量和单价输入框应右对齐显示数字.
- 明细表应右对齐显示已保存金额.
- 在明细可编辑期间, 明细表应居中显示移除操作.
- 点击可见的上传附件按钮时, 浏览器应打开文件选择器. 保存后重新进入详情应显示文件名. 订单通过后, 页面应隐藏上传和删除入口.
- 在创建或编辑请求期间, 页面应锁定表单输入.
- 在创建或编辑请求期间, 编辑布局应禁用保存和取消.
- 当创建或编辑成功时, 页面应返回来源列表.
- 当用户从列表重新打开已保存的订单时, 页面应显示已提交的备注.
- 当用户改动备注后再改回原值时, 页面应保持未保存提示.
- 当用户在编辑页再次保存时, 页面应使用回读的版本修改同一订单.
- 当用户在编辑页提交审批时, 页面应展示已提交订单的只读详情.
- 当两个请求使用同一版本并发修改时, 接口应只接受其中一次.
- 当并发修改完成后, 回读值应与成功请求一致.
- 在双标签页回归中, 浏览器用例应在任一写入到达服务端前发起两个保存操作.
- 浏览器用例应核对两次保存使用同一订单 ID.
- 浏览器用例应核对两次保存使用同一非空版本.
- 当第一个标签页的保存成功后, 浏览器用例应将第二个标签页已发起的请求原样放行.
- 当接口收到过期版本的编辑请求时, 接口应返回 HTTP 409.
- 当接口拒绝过期版本时, 唯一错误的 `extensions.code` 应为 `Conflict`.
- 当接口拒绝过期版本时, 错误的 `extensions.reason` 应为 `RevisionChanged`.
- 当接口拒绝过期版本时, 响应中应无编辑成功结果.
- 当接口拒绝过期版本时, 页面应显示该错误的非空消息.
- 当接口拒绝过期版本时, 页面应保留该标签页输入.
- 当用户重新打开该订单时, 页面应显示先前保存成功的备注.
- 当草稿提交后, 发起人可在审批前撤回. 另一账号驳回后, 发起人可编辑并重提. 审批通过后, 发起人重新打开订单应只能查看.
- 当调用方传入 `checkpoint(page, label)` 时, 浏览器用例应在关键状态调用该函数, 供本轮执行器采集证据.
