# 审计日志

审计写入与 GraphQL 请求日志共用字段脱敏规则. 登录密码/验证码/关联凭证和返回的令牌以 `[REDACTED]` 保存. 查询时使用 `traceId` 关联请求, 通过 `isSuccess` 和错误信息判断处理结果. 升级前写入的记录保留原内容, 需按项目的数据保留要求处理.

服务启动时从 `AuditLogsModuleOptions` 配置节读取默认审计级别:

```json
{
  "AuditLogsModuleOptions": {
    "DefaultAuditLevel": "None",
    "RetentionDays": 365
  }
}
```

`None` 仅记录单独开启的操作, `MutationOnly` 默认记录 Mutation, `All` 默认记录 Query/Mutation/Subscription. 未配置时使用 `None`. 修改配置后重启服务生效.

配置优先级为字段 > 所属操作扩展类型 > 全局默认. 类型和字段配置的声明先后顺序不影响优先级.

```csharp
protected override void Configure(IObjectTypeDescriptor<OrderMutation> descriptor)
{
    descriptor.AuditFieldsImplicitly(AuditLevel.MutationOnly);
    descriptor.Field(x => x.SaveOrder(default!)).Audit();
    descriptor.Field(x => x.PreviewOrder(default!)).Audit(false);
    base.Configure(descriptor);
}
```

无参数 `AuditFieldsImplicitly()` 表示该类型采用 `All`, `.Audit()` 表示单个字段开启. 自动生成的审批/删除字段采用其实现类型的配置, 也可按生成后的字段名使用 `.Audit(false)` 或 `.Audit()` 单独配置. `authenticate`/`federateAuthenticate`/`resolveLogin`/`linkLogin`/`registerAndLinkLogin`/`register`/`cancelAuthentication` 具有内置的字段级开启配置, 显式字段配置可以覆盖.

已登录用户通过 `myRecentLogins { signedInAt loginProvider clientIp }` 查询本人最近 20 次成功登录. 登录渠道和归属来自签发的会话. 新增可空字段 `LoginUserId` / `LoginProvider` 和按账号与创建时间的复合索引, 升级前缺少归属的日志保留原值, 无需回填. 审计保留期同样适用于个人登录记录.

`auditLogs` 使用已有审计查询权限和租户过滤. `filter` 支持 ID/追踪标识/操作名/操作类型/操作人/成功状态/客户端 IP/租户/创建时间, `sort` 支持排序, `skip`/`take` 控制分页. 详情通过 `filter: { id: { eq: id } }` 查询, 按需选择 `operation`/`variables`/`result` 等字段.

将响应头 `X-Trace-Id` 传给 `auditLogs(filter: { traceId: { eq: $traceId } })` 可定位同一链路上的审计记录. `traceId` 对历史记录可为空. [按追踪标识查询](https://docs.geexcode.com/docs/main/advanced/extensions/audit-logs#find-by-trace).

## 开发期检查

在管理员查询 `auditLogs` 时, 用 `query.aggregate` 核对分页读取. 当 `deleteAuditLogs` 完成后, 用同一筛选重新加载记录. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/audit-logs) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
