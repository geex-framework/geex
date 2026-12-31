# 宿主和隔离

## 确认测试真正启动了什么

- 从测试项目的 `ProjectReference`/包引用/链接的源文件和测试入口反查有效依赖. `WebApplicationFactory<TEntryPoint>` 的泛型参数可能指向测试工程自有的 `Program`. 沿 `CreateHostBuilder`/`ConfigureWebHost` 或自定义工厂追到实际加载的 `GeexEntryModule` 和模块依赖, 对照目标应用的装配.
- 读 `TestBase`/`TestsBase` 和测试集合的初始化/释放逻辑. 区分每个用例的新作用域和多个用例共用的工厂. 从宿主已解析的服务确认替换范围. 例如仓库探测器由替身返回时, 能验证应用如何处理回执, 外部系统是否执行还需要单独的证据.
- 如果测试入口只接受指定运行环境或所有权标记, 使用项目提供的执行器. 从回执核对源码版本/框架提交或包版本/测试工程/筛选式. 本机只读检查代码即可确定入口时, 不必启动共享环境.

## 确认资源归属

| 环境 | 运行前 | 结束时 |
| --- | --- | --- |
| 工厂分配的临时数据库 | 核对配置覆盖顺序和连接中最终生效的库名, 确认宿主与断言连接同一专用库. | 由创建者按本轮记录的准确实例和库名清理. 当前活动库与预期不符时停止清理并查明原因. |
| 执行器管理的共享栈 | 确认运行标识/排他锁/预置数据/可用时间和实际栈. | 沿用执行器的清理与释放流程. 测试夹具只处理自己拥有的数据. |
| 内存宿主或外部服务替身 | 检查替换是否在宿主创建之前生效, 列出真实与模拟的边界. | 释放客户端/作用域和宿主. 结论限于已加载的中间件和实现. |

MongoDB.Entities 的 `DB.DefaultDb` 等静态状态可能跨夹具共享. 使用不同库名仍需核对同一进程内宿主是否会互相覆盖. 事务用例应确认目标部署支持事务并可写. Redis 缓存/订阅主题/临时文件和后台任务也按项目约定隔离. 如果存在共享可变状态, 沿用集合串行或执行器锁, 让可独立的用例保留并行能力.

构造稳定且可识别的前置数据. 对需要跨请求持久化的前置记录先完成提交. 断言时新建请求或作用域, 避免同一 `IUnitOfWork` 的跟踪对象掩盖未提交的修改. 先读夹具的作用域初始化逻辑. 如果回读时提升了身份或使用了 `DisableAllDataFilters()`, 该结果只能证明持久化状态. 验证可见性时应由原普通用户重新请求.

对冲突用两个独立作用域从同一版本出发, 对重试沿用同一业务操作标识并核对条数. 对异步交接按关联 ID 等待可观察结果, 设置与业务时限相符的上限, 超时时记录最后状态.

<a id="results"></a>
## 核验执行结果

当项目允许直接使用 `dotnet test` 时, 下面的 PowerShell 示例适用于支持 VSTest TRX 的测试工程. `$buildTarget` 包含 `$testProject` 和所需依赖. `$configuration`/`$filter`/`$expected` 分别取自本次构建配置/筛选条件/事先核实的用例数. `$results` 使用本轮专属输出目录, `$skill` 指向本技能目录. 多目标工程按实际框架分别执行并分开保存报告.

```powershell
dotnet build $buildTarget -c $configuration
if ($LASTEXITCODE) { throw '构建失败' }
dotnet test $testProject -c $configuration --no-build --filter $filter --results-directory $results --logger 'trx;LogFileName=run.trx'
if ($LASTEXITCODE) { throw '测试执行失败, 检查本轮原始报告' }
pwsh -NoProfile -File "$skill/scripts/Test-Trx.ps1" -Path (Join-Path $results 'run.trx') -ExpectedCount $expected
if ($LASTEXITCODE) { throw '实际结果与预期不一致' }
```

脚本用 PowerShell 7 只读检查一个平铺报告. 成功要求运行完成, 总数/执行数/通过数/结果行数均等于预期正整数, 每行均通过且执行 ID 唯一. 可用 `-RequiredName` 指定一个必须出现的完整 `testName`, 在 PowerShell 中直接调用脚本时也可传入名称数组. 同数目的其他测试可能匹配错误的筛选式, 还需对照用例名称和运行回执. 脚本不证明报告对应的构建版本.

若项目允许跳过/重试合并或使用嵌套数据驱动结果, 按项目报告解释父子计数/跳过原因和实际通过范围. 发现零命中时, 先对照同一工程和配置下列出的测试名称, 再检查筛选表达式/适配器/容器内运行目录.
