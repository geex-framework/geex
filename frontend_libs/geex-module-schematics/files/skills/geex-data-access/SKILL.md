---
name: geex-data-access
description: 在 Geex 和 MongoDB.Entities 中实现或排查 IUnitOfWork 查询与保存/关联导航/批量加载/事务. 用于定位关联为空或串行查询过多/修改未落库/并发写入和回滚异常.
---

# Geex 数据访问

先选一个可核对的业务对象, 沿调用入口找出实际注入的 `IUnitOfWork`/实体存储根/查询提供程序和提交方. 从目标工程引用或还原清单确认 Geex 与 MongoDB.Entities 的版本. 当应用使用自定义工作单元或原生 Driver 时, 按实际会话和调用链判断框架哪些步骤生效.

## 读取

- 从同模块已验证的业务查询开始. 例如 `work.Query<Order>().Where(x => x.CustomerId == customerId)` 仅表示一个查询条件. 保留调用方已有的租户/数据范围/状态限制. 项目经 `QueryRequest<T>` 或专用处理器添加约束时, 继续复用该入口. 详情按同一范围加主键条件.
- 需要服务端筛选/排序/分页时, 让查询保持在可翻译的提供程序上, 到确实需要结果时再执行. 比较分页前的总数和当前页的 ID. 先转成内存集合再 `AsQueryable()` 会改变执行位置. 对相同排序值使用宿主支持的稳定次序.
- 对存储字段或可翻译的只读 getter, 可直接使用 `query.Min(x => x.Remaining)` 和 `query.Max(x => x.Remaining)`. 排查聚合时用同一查询的 `Select(x => x.Remaining).Min()` 或 `.Max()` 对照, 保留相同过滤条件和跟踪设置.
- 如果关联缺失/嵌套列表慢/计算属性触发逐条查询, 读[导航与批量加载](references/navigation.md). 分开核实源数据/实际发出的查询与最终投影, 比较一条和多条父记录.

## 写入

- 查创建路径中 `Attach` 的实际位置, 修改时使用同一工作单元跟踪的实体和领域方法. 读到 ID 只说明对象已有标识. 在提供 `QueryEntityTrackingMiddleware` 的宿主, GraphQL Query 可能将 `EntityTrackingEnabled` 置为 `false`. 这会影响后续挂接和变更检测. 沿项目既有命令入口写入.
- 当保存跨实体/跨事件或混用 Driver 时, 读[保存与事务](references/transactions.md). 在写代码前明确哪个入口保存/何时提交/谁能重试.
- 对 v11 中实现 `MongoDB.Entities.IRevisioned` 的实体, 编辑时校验客户端读取的 `Revision`, 保存后用独立请求核对最新版本. Mutation 的返回值可能在提交前生成. 发生冲突时先回读并保留用户输入.
- 对有并发条件的写入, 让存储层在同一次写入中核对版本或预期状态. 原生条件更新应区分没有匹配与匹配后值未变. 如果业务允许重试, 用同一操作重复请求并检查最终条数和副作用.

按项目约定构建后运行受影响用例. 在指定的隔离数据源中从新工作单元回读结果. 报告涉及的入口/数据范围/实测结果, 性能结论附实际查询次数和数据规模.
