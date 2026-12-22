# 后台任务

## 模块和调度开关

`BackgroundJobModuleOptions.Enabled` 默认为 `true`. 设为 `false` 时, 宿主跳过任务查询/进程内调度器和所有 Cron 任务. 只需暂停定时任务时, 将 `BackgroundJobModuleOptions.Disabled` 设为 `true`, 保留进程内调度和任务查询. 这两个开关都在启动时生效. 暂停 Cron 调度期间, `AddJob<T>()` 跳过注册和表达式检查.

## 查询状态和执行历史

GraphQL 字段 `jobState` 返回任务状态. 嵌套字段 `executionHistories` 按 `JobName` 查询执行时间/结果和错误信息. 使用任务管理页的普通用户或角色需要授予 `BackgroundJobPermission.QueryJobStates`, 权限值为 `BackgroundJob_query_jobState`.

V11 中, 原先构造 `QueryJobExecutionHistoryRequest` 的调用方改为在 `jobState` 的 `items` 中选择 `executionHistories`. 服务端直接访问 [JobState.ExecutionHistories](src/Core/JobState.cs).

匿名请求返回 HTTP 401. 已登录用户缺少有效授权时返回 HTTP 403. 权限覆盖全部任务状态和历史. Geex 的 RBAC 按操作和字段匹配授权, 配置角色时应一并检查已有的查询通配授权.

在管理端打开 *后台任务*, 点击任务行的 *查看*, 在 *执行历史* 模态框内核对执行结果/起止时间/失败摘要. 历史按执行开始时间倒序排列, 每页 10 条. 点击页码查看更早的执行记录. 若读取失败, 点击 *刷新* 重试当前页. 点击右上角关闭按钮或按 Esc 返回原列表.

使用 `@geexcode/geex-extensions-background-job` 时, 任务列表调用 `geex.backgroundJob.loadJobStates()`. 升级时将对列表项 `executionHistories` 的读取迁移到 `geex.backgroundJob.loadJobHistory({ id: job.id, skip: 10, take: 10 })`. 这里的 `id` 为任务状态 ID, 返回结果包含这一页的 `items` 和该任务的 `totalCount`.

有状态任务执行失败时, 基类会在新工作单元中更新执行时间和失败摘要, 保留上一次成功保存的业务状态. 摘要只显示首行, 最长 500 个 UTF-16 代码单元. 完整异常见任务日志. 存量历史无需迁移.

## 定时任务并发

`CronJob<T>.IsConcurrentAllowed` 控制同一实例能否重叠执行. 允许并发时, 到达下一次计划时间会启动新一轮, `IsBusy` 在最后一次执行退出后恢复为 `false`. 宿主停止时, 调度循环向各轮任务传递取消令牌并等待它们退出. `Run` 应将令牌传给可取消的异步操作.

## 提交后调度

```csharp
uow.ScheduleFireAndForgetTask(task, afterSaveChange: true, delay: TimeSpan.FromSeconds(1));
await uow.SaveChanges();
```

- 普通工作单元保存成功后受理任务. 使用显式事务时, 最后还需提交事务. 回滚会丢弃待执行的任务. 同一事务内多次保存只触发一次同号任务.
- 若需要立即调度, 可直接调用 `await scheduler.Schedule(task, delay)`. 返回值表示是否受理. 当同号任务正在等待/执行或响应取消时, 新请求返回 `false`. 通过 `scheduler.Cancel(id)` 请求取消, 等任务退出后才可重用该 ID.
- 任务驻留当前进程, 受理 1 小时后请求取消. 进程重启后需由业务恢复待执行工作.

业务数据保存后才可发布的通知使用 `uow.DbContext.AfterSave(key, action)`. 下一次保存时将回调纳入当前事务, 提交时执行, 同一个键只保留最后一次登记. 在两次保存之间登记的回调会等待下一次保存. 直接操作事务而不经过实体保存时, 使用 `AfterCommit(key, action)` 关联该事务. 不支持事务的数据库在成功保存后执行回调.

## 升级指引

- `ScheduleFireAndForgetTask` 和 `Schedule` 的延迟统一为 `TimeSpan`. 毫秒参数改用 `TimeSpan.FromMilliseconds(value)`, 秒级配置使用 `TimeSpan.FromSeconds(value)`. `Schedule` 返回 `Task<bool>`, 修改引用方后重新构建.
- `CronJob<T>` 由 .NET 的 `BackgroundService` 托管, 使用 Cronos 计算下一次执行时间. 通过 `services.AddJob<T>()` 注册, 覆写 `Run` 实现业务处理. 依赖 `EasyCronJob.Abstractions.CronJobService` 的类型判断改用具体任务类型. 自定义调度循环改为覆写 `ExecuteAsync`, 并将停止令牌传递给异步等待和任务.

## 开发期检查

当页面请求 `jobState` 时, 按返回的任务标识核对状态. 查询耗时只覆盖请求窗口, 任务运行耗时从任务记录读取. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/background-job) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
