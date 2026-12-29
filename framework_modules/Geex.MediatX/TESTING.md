# RabbitMQ 分布式事件回归

[独立测试工程](tests/MediatX.RabbitMQ.Tests/MediatX.RabbitMQ.Tests.csproj)通过真实 RabbitMQ 验证 `IUnitOfWork.Notify` 和 `IMediator.PublishDistributedEvent`. 覆盖同一入口模块发收和分开容器发收两种装配.

- 在同宿主通知依赖离线期间, 当按具体类型/对象/接口发布原单或调用 `PublishRequired` 时, 独立见证队列应收到完整原单. 入库订阅应在通知恢复前记账. 当通知恢复后, 账本应有一份通知.
- [路由单测](tests/MediatX.RabbitMQ.Tests/MediatorRoutingTests.cs)用记录调用的发送器核对路由/取消/错误传播. 本地处理器与流式请求走原生 MediatR 管线.
- 在首单通知仍等待期间, 入库账本应包含第二单的 7 件. 同一通知订阅的在途峰值应为 1. 比较同宿主和分宿主, 保留不等待的对照组.
- 若[处理器作用域释放失败](tests/MediatX.RabbitMQ.Tests/SubscriptionLifecycleTests.cs), 则订阅应收到原单重投. 去重按订阅/路由和成功窗口独立验证.
- 若代理记录本队列已有四次死信, 则下一次处理失败应转入死信交换机. 用代理死信路由产生真实头.
- 若[回环连接中断](tests/MediatX.RabbitMQ.Tests/ConnectionRecoveryTests.cs), 则重连后的订阅应能处理未确认的原单. 在关闭去重并模拟慢打印时, 旧通道的延迟关闭通知不应打断重投或导致再次打印. 当代理在重连后删除队列时, 订阅应恢复并处理下一张新标签. 单独验证启动中断/正常排空/超时后重新收货及并发发送跨帧消息.
- 当[发货员通过工作单元](tests/MediatX.RabbitMQ.Tests/BusinessDispatchTests.cs)以具体类型或对象发布包裹时, 收货端应收到原单.
- 在通知服务无法连接期间, 入库订阅应能独立登记首单. 若恢复连接后的首次通知异步失败, 则通知订阅应在重投后发出原单通知. 当发货员在去重窗口内重复发送原单并继续发下一单时, 两份 MongoDB 账目应按单号分别保留各一条正确记录. 覆盖 Geex 模块扫描和独立服务显式注册.
- 当订阅者在线时, 接收方应收到原事件的编号/目的地/重量. 对仅公开 getter 的不可变事件, 见证队列和入库账本应保留构造函数接收的业务值. Geex 入口模块使用 `JsonExtension.DefaultSerializeSettings`. 对仅在本地使用的派生属性, 事件作者可标注 `[JsonIgnore]`.
- 当已绑定的接收方在发布前停止时, 新建的同名接收方应在保留期内收到该事件.
- 若收货端首次登记时同步抛错或异步等待后失败, 则接收方应收到原单重投. 当原单处理成功后, 接收方应能继续处理下一单.
- 若没有订阅者, 则回退队列应保留可读取的原事件.
- 当[独立收货进程](tests/MediatX.RabbitMQ.Tests/DispatchRecoveryTests.cs)在写账后且尚未完成处理时退出, 重启的接收方应收到原单. 当后续订单送达时, 按业务单号去重的收货账本应各记一笔. 该场景采用单个收货员, 幂等由业务处理器保证.

## 运行

从仓库根目录使用 PowerShell 7.3 或更新版本. 先核对本机 Docker 上下文和服务占用, 准备 [RabbitMQ](tests/MediatX.RabbitMQ.Tests/compose.yaml) 和 [MongoDB](../../scripts/testing/services.compose.yaml) 镜像.

```powershell
docker context show
docker compose ls
docker image inspect rabbitmq:4-alpine mongo:6.0.25 --format '{{.Id}}'
pwsh -NoProfile -File scripts/testing/test-server.ps1 -Suite RabbitMQ
```

[共用入口](../../scripts/testing/practices.md)独立构建/发现/执行用例. 每轮使用新的项目名/回环端口/虚拟主机/凭据和内存存储, 在本轮 MongoDB 单节点副本集中初始化工作单元. 进程恢复测试仅终止自己启动的收货进程. 运行结束后脚本核对容器和网络归属并回收本轮服务. `.test-evidence/<RunId>/` 下保留计划/测试回执和 `receiving/` 下的收货账本和通知回读. PR 作业同时上传这些合成业务记录.
