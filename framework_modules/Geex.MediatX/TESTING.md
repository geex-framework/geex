# RabbitMQ 分布式事件回归

[独立测试工程](tests/MediatX.RabbitMQ.Tests/MediatX.RabbitMQ.Tests.csproj)在同一进程的两个独立依赖注入容器中分别装配发送方和接收方, 通过真实 RabbitMQ 验证 `IMediator.PublishDistributedEvent`. 发送方没有本地处理器. 当订阅者存在时, 接收方应收到原事件的编号/目的地/重量. 当已绑定订阅的接收方在消息发布前停止时, 新建的同名接收方应在队列保留期内收到离线期间的原事件. 当收货端在登记首单前临时抛出一次 I/O 异常时, 收货端应收到原单的重投, 并继续处理下一单. 若没有订阅者, 则回退队列应保留可读取的原事件.

## 运行

从仓库根目录启动 PowerShell 7. 先确认本机 Docker 上下文和可用资源. [Compose 配置](tests/MediatX.RabbitMQ.Tests/compose.yaml)使用动态回环端口/独立网络和内存存储. 每次使用新的项目名和密码, 测试进程只连接本机的 `geex_test_` 虚拟主机. 测试会创建交换机/队列并消费消息. 测试工程可单独运行, 不依赖 MongoDB/Redis 或 Geex.Tests 的宿主.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$dir = 'framework_modules/Geex.MediatX/tests/MediatX.RabbitMQ.Tests'
$project = 'geex-mq-' + [Guid]::NewGuid().ToString('N')
$compose = @('compose', '-p', $project, '-f', "$dir/compose.yaml")
$env:GEEX_RABBITMQ_TEST_PASSWORD = [Guid]::NewGuid().ToString('N')
$env:GEEX_RABBITMQ_TEST_VHOST = "geex_test_$project"
docker context show
docker @compose config --services
docker @compose ps -a
docker @compose up -d --wait broker
$address = docker @compose port broker 5672
if ($address -notmatch '^127\.0\.0\.1:(\d+)$') { throw '检查代理回环端口' }
$env:GEEX_RABBITMQ_TEST_PORT = $Matches[1]
dotnet test "$dir/MediatX.RabbitMQ.Tests.csproj" -c Release --results-directory ".test-evidence/$project" --logger trx
```

## 回收

测试进程退出后, 在原终端核对本轮的项目名/实例/网络和端口. 当确认资源只由本轮测试占用时, 执行以下命令. 回收时仍需保留本轮环境变量供 Compose 解析配置.

```powershell
docker @compose ps -a
docker network inspect "${project}_default" --format '{{json .Containers}}'
docker @compose down
docker @compose ps -a
docker network ls --filter "name=$project"
docker volume ls --filter "name=$project"
Remove-Item Env:GEEX_RABBITMQ_TEST_PASSWORD, Env:GEEX_RABBITMQ_TEST_VHOST, Env:GEEX_RABBITMQ_TEST_PORT -ErrorAction SilentlyContinue
```
