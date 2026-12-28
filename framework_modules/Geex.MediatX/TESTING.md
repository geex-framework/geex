# RabbitMQ 分布式事件回归

[独立测试工程](tests/MediatX.RabbitMQ.Tests/MediatX.RabbitMQ.Tests.csproj)通过真实 RabbitMQ 验证 `IMediator.PublishDistributedEvent`. 发送方没有本地处理器. 发送方和接收方各自装配依赖注入容器.

- 当订阅者在线时, 接收方应收到原事件的编号/目的地/重量.
- 当已绑定的接收方在发布前停止时, 新建的同名接收方应在保留期内收到该事件.
- 若收货端首次登记时同步抛错或异步等待后失败, 则接收方应收到原单重投. 当原单处理成功后, 接收方应能继续处理下一单.
- 若没有订阅者, 则回退队列应保留可读取的原事件.
- 当[独立收货进程](tests/MediatX.RabbitMQ.Tests/DispatchRecoveryTests.cs)在写账后且尚未完成处理时退出, 重启的接收方应收到原单. 当后续订单送达时, 按业务单号去重的收货账本应各记一笔. 该场景采用单个收货员, 幂等由业务处理器保证.

## 运行

从仓库根目录使用 PowerShell 7.3 或更新版本. 先核对本机 Docker 上下文和服务占用, 准备 [Compose 配置](tests/MediatX.RabbitMQ.Tests/compose.yaml)中的镜像.

```powershell
docker context show
docker compose ls
docker image inspect rabbitmq:4-alpine --format '{{.Id}}'
pwsh -NoProfile -File scripts/testing/test-server.ps1 -Suite RabbitMQ
```

[共用入口](../../scripts/testing/practices.md)独立构建/发现/执行用例. 每轮使用新的项目名/回环端口/虚拟主机/凭据和内存存储. 进程恢复测试仅终止自己启动的收货进程. 运行结束后脚本核对容器和网络归属并回收本轮服务. `.test-evidence/<RunId>/` 下保留计划/测试回执和 `receiving/` 下的收货账本.
