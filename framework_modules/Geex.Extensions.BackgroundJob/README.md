# 后台任务

## 查询状态和执行历史

GraphQL 字段 `jobState` 返回任务状态. 嵌套字段 `executionHistories` 按 `JobName` 查询执行时间/结果和错误信息. 使用任务管理页的普通用户或角色需要授予 `BackgroundJobPermission.QueryJobStates`, 权限值为 `BackgroundJob_query_jobState`.

匿名请求返回 HTTP 401. 已登录用户缺少有效授权时返回 HTTP 403. 权限覆盖全部任务状态和历史. Geex 的 RBAC 按操作和字段匹配授权, 配置角色时应一并检查已有的查询通配授权.
