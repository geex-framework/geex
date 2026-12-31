# 批量日志写入

文件和 Elasticsearch 提供程序按 `provider` 分别报告待确认条数 `geex.logging.backlog`/丢失条数 `geex.logging.dropped`/错误次数 `geex.logging.write.errors`. 在宿主关闭时, [批量写入器](src/Commom/BatchingLoggerProvider.cs)等待队列排空, 超过 `ShutdownTimeout` 后按 `shutdown` 计入仍未确认的条目.

当 [Elasticsearch](src/Core/Elasticsearch/EsLoggerProvider.cs) 返回逐条结果时, 提供程序应先从积压中扣除全部已确认项, 再对每条拒绝调用 `FailureCallback`. 即使回调阻塞至关停超时, 拒绝项也只按 `elasticsearch_item` 计一次, 成功项不计为丢失. 当响应无法核对整批结果时, 写入器应报告整批失败. [回归用例](../Geex.Tests/UnitTests/BatchingLoggerTests.cs).

## 按操作遮蔽字段

当同名字段只在特定 GraphQL 操作中表示敏感数据时, 扩展应在根字段的描述器上调用 `RedactLogFields`. 例如[验证码](../Geex.Extensions.Captcha/src/Gql/CaptchaMutation.cs)声明 `.RedactLogFields("code", "key")`. 追踪和审计会在本次操作的输入/输出中遮蔽这些字段及其别名/变量和默认值. 普通租户创建中的 `code` 仍可用于核对业务记录. [用例](../Geex.Tests/SchemaTests/AuditLogsTypeInterceptor.Tests.cs).
