---
name: geex-backend
description: 开发或排查 Geex .NET 业务模块/宿主装配/领域实体/MediatX 请求与处理器, 包括模块未加载或处理器无法解析. 适用于服务端结构和命令处理, 单纯修改查询条件或页面布局时无需加载.
---

# Geex 后端模块

从调用方追到实际运行的宿主. 读目标项目的目录约定和一个已接入的同类模块. 从应用工程的 `ProjectReference`/`PackageReference` 及实际还原结果确认 Geex 和分析器版本. 有源码引用时核对检出提交, 使用包时按对应版本的公开签名和编译结果取舍. 目录名/命名空间/解决方案名由目标项目决定.

## Geex v11 的业务契约

- 当操作由一个实体完成时, 优先把业务判断放在 ActiveEntity 的构造函数或方法中. 跨实体编排按调用边界选用 Request + Handler. 将存储映射和 GraphQL 配置放在同一实体的 `<Entity>.Convention.cs`.
- 创建/编辑/查询/状态转换分别定义输入. 对局部更新, 先判断 `HotChocolate.Optional<T?>.HasValue`, 再按业务含义处理 `Value`. 省略字段保留原值, 允许清空的标量可接受 `null`, 集合用 `[]` 清空. 保留 `false` 和 `0`.
- 对标准全栈模块, 先核对项目是否采用 `geex generate` 和 `.geex/business`. 若采用, 则从工程根目录执行 `pnpm --dir client/admin/ClientApp exec geex generate <契约路径> --schema <当前宿主的服务端SDL路径或URL> --dry-run` 核对注册和生成范围. 若与宿主的 GraphQL 字段或类型重名, 则先调整源契约再预演. 业务规则放在生成区段外.

## 实体直审和业务验证码

- 对实现 `IApproveEntity` 和 `IRevisioned` 的实体, 服务端将用户审阅的 `RevisionTarget` 集合交给 `work.SubmitAsync<T>`/`ApproveAsync<T>`/`UnSubmitAsync<T>`/`UnApproveAsync<T>`. 在入口核对该动作的权限, 在所属工作单元提交. GraphQL 使用 `IHasApproveMutation<T>` 并逐字段授权.
- 当直审受关联流程或其他业务状态约束时, 在模块注册 `IDirectApprovalRule<T>`. 在 `Validate(work, action, entities)` 只读核对整批记录. 用第二行被拒的批次验证首行状态和领域事件均未改变.
- 若接口和具体类均可直审, 则按业务适用范围选择一个契约注册每条规则. 交叉验证两种入口均执行具体类/基类/接口上适用的规则. 核对每个注册项收到一次匹配批次, 再按记录的具体类型检查直审事件.
- 当业务操作需要独立验证码时, 在模块用 `services.AddCaptchaPurpose(CaptchaPurpose.FromValue("ConfirmOrder"), CaptchaProvider.Sms)` 声明用途. 在已授权入口从当前记录推导验证目标及投递手机号, 使用 `work.SendCaptchaAsync` 签发. 图片用途指定 `CaptchaProvider.Image` 并省略手机号.
- 当用户提交业务请求时, 服务端应重新推导同一目标, 在变更前通过 `work.RequireCaptchaAsync` 一次性核销. 验证跨用途/租户/目标及重放失败. 匿名 `generateCaptcha` 用于内置认证场景.

## 从需求选择落点

| 任务 | 实现和观察位置 |
| --- | --- |
| 增加已有业务动作 | 先找现有的 API 入口/应用服务/请求处理器和实体方法. 在领域内维护状态变化, 由应用层组织跨实体步骤和提交边界. 仅有传输字段变化时沿用原调用链. |
| 新增模块或接入扩展 | 查宿主启动时使用的入口模块, 沿 `DependsOn` 追到业务模块. 同时核对项目引用/模块选项/注册的程序集. 复用现有 Geex 扩展前, 先确认目标宿主实际启用了它. |
| 增加持久化实体 | 对照同模块的 `Entity<T>`/领域接口/构造和映射约定. 将必需字段和不变量放入创建或修改路径. 涉及存量字段/索引时查项目已有迁移入口, 验证旧记录读取及新记录写入. |
| 跨模块调用 | 优先用目标模块已公开的请求/服务接口. 在使用 MediatX 的模块, 对齐 `IRequest<TResult>`/`IRequestHandler<TRequest, TResult>` 和 `IUnitOfWork.Request` 的实际类型, 传递取消令牌. 事件用于接收后续通知的场景, 依赖结果的步骤等命令返回. |

需要写模块或定位注册失败时, 读[装配和命令示例](references/module-and-command.md). 修改数据关系/提交语义时追踪当前工作单元. 对外暴露字段时从宿主的实际 Schema 或 HTTP 响应核对请求与返回类型.

## 验证

按目标工程说明构建依赖和受影响宿主, 再运行对应测试. 新模块从实际宿主的作用域调用入口, 核对处理器返回和重新查询的结果. 写入失败时用新作用域检查数据及相关事件效果. 如多个宿主共用模块, 按各自启用的功能分别检查. 交付时分清编译成功/服务可解析/业务结果已回读.
