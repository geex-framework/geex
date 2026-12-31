---
name: geex-framework-maintenance
description: 维护 Geex 框架或扩展的公共契约, 评估 .NET/GraphQL/Angular/模块模板的联动及下游迁移范围, 验证实际使用的源码或 NuGet/npm 包. 适用于破坏性变更评估和消费版本不一致的排查.
---

# Geex 框架变更与下游迁移

从一个调用方可观察的行为开始. 先定位公开入口所在的仓库和项目, 记录本次候选提交/未提交差异, 再选一个实际使用该行为的调用方. 只沿受影响的路径检查. 只读评估时列出已有证据和待验证项, 保持仓库和运行环境不变.

## 从调用方反查生效版本

| 调用方式 | 开发者应确认的证据 |
| --- | --- |
| .NET 源码或子模块 | 从宿主 `ProjectReference` 解析实际工程路径. 对子模块分别读父仓记录的提交和子仓 HEAD/工作区差异, 核对编译输入是否包含本次修改. |
| NuGet | 从消费工程和版本管理文件查要求的版本, 对照本次还原的 `obj/project.assets.json` 中选定目标框架的包与资产. 涉及分析器时还要查编译器加载的 DLL. |
| Angular 库 | 追踪导入名/路径别名/工作区依赖和锁文件, 再查实际解析的包目录/`exports`/类型和运行文件. 使用本地 `dist` 时确认来自当前候选构建. |
| 已安装模板 | 从宿主 `.geex/modules.json` 找到实际安装路径, 对照 [模板源](../../frontend_libs/geex-module-schematics/files/extensions) 和宿主本地修改. 升级 npm 包后另查已复制的源文件. 用不同安装名和自定义路径复核 [add/sync/check](../../frontend_libs/geex-module-schematics/README.md#source-modules) 对原模板注册和依赖的判定. 覆盖无路由模板和登录专用入口. 对已有锁文件的缺包场景, 按提示同步/更新锁/复检, 再验证冻结安装. |

## 确定需要一起验证的契约

按[根目录约定](../../AGENTS.md)中的"破坏性变更与项目迁移"处理下游影响.

- 当公共契约发生变化时, 开发者应对照原调用方式识别破坏性变更, 列出受影响的项目及需要迁移的调用.
- 当验证新行为时, 开发者应使用当前推荐的调用方式核对结果.
- 当改变公共 .NET 签名或模块默认行为时, 开发者应从 [模块注册](../../framework_modules/Geex.Abstractions/src/GeexModule.cs) 追到实际启用的扩展, 在消费工程中验证服务解析和当前公开入口的调用结果.
- 当改变查询/保存语义时, 追到实际提供程序/工作单元/提交方. 用可识别的旧记录和新写入核对读取结果, 失败或冲突后从独立作用域回读. 批量加载变更另对照相同选择集下的返回值与查询次数.
- 当改变 [GraphQL 根字段](../../framework_modules/Geex.Abstractions/src/Gql/Types/TypeRoots.cs) 或公开类型时, 开发者应从装配该模块的宿主取得候选 Schema, 对照原操作的参数默认值/空值/枚举/分页和选集定位受影响的请求. 验证时以实际身份执行更新后的操作, 核对 `data`/`errors` 及写入结果.
- 当改变 HTTP 端点时, 按调用方式核对请求身份/状态码/响应头和内容. 例如 [Blob 下载](../../framework_modules/Geex.Extensions.BlobStorage/README.md) 要覆盖直接打开链接和图片预览, 对照匿名请求与不同登录会话.
- 当公共行为能从页面或模板触发时, 从 [前端约定](../../frontend_libs/AGENTS.md) 选择库包/模板/宿主入口. 已安装模块验证本地定制保留, 新安装模块验证依赖/注册及实际调用.
- 当调整[异常页](../../frontend_libs/geex-angular/README.md#exception-pages)时, 复核根路由匹配顺序和宿主的个人中心配置. 用真实登录状态分别验证 403/404/500 和业务失败操作. 500 应覆盖直接访问/持续失败刷新/恢复后重试. 当调整静默请求时, 对照校验请求和普通请求的 401/服务不可用/GraphQL 错误反馈.
- 当调整租户深链时, 从[启动服务](../../frontend_libs/geex-angular/src/startup/geex-startup.service.ts)追到授权扩展和宿主的第一条匹配路由. 在已有会话下验证失败期间的请求, 再从同一页面重试和手选. 当调整[组织层级](../../frontend_libs/geex-extensions-identity/src/org-hierarchy.ts)时, 用缺层和相似前缀数据分别核对列表筛选/单项引用/用户编辑及个人资料.
- 当移除公开符号或修改默认值时, 用旧调用场景核对替代入口和可见结果. 核对 [升级检查](../../frontend_libs/geex-module-schematics/bin/migrations.mjs) 对旧路由和宿主配置的定位, 区分需人工处理的阻断项与部署提示. 检查源码和配置原件未被误删或改写.
- 对跨页选择或导出契约变更, 应在实际消费包中分别验证表头选本页/工具栏选全部/跨页取消一行/筛选后清空. 读取下载文件并核对记录标识和可见业务列. 对批量删除, 应在隔离数据中核对确认范围及未选中记录的回读结果.
- 当共享布局或主题变化时, 应核对内置独立路由/内嵌视图/有宿主定制的页面. 在实际构建中检查 Delon 和 NG-ZORRO 渲染出的层级及计算样式. 对照普通行和带图标的行, 检查单一标题/筛选换行/多页签/选择和清空/长内容滚动. 将重现差异的视口和操作随验证结果记录.

## 证明交付物能被使用

1. 按 [后端验证入口](../../framework_modules/AGENTS.md) 或前端约定构建并实跑受影响的用例. 例如收藏字段变更, [后端用例](../../framework_modules/Geex.Tests/FeatureTests/Favorites.Tests.cs) 可通过 `GEEX_FAVORITES_TEST_EVIDENCE` 导出 `schema.graphql`. 将该文件交给[收藏包测试](../../frontend_libs/geex-extensions-favorites/tests/favorites.test.mjs), 核实操作校验实际执行.
2. 当任务涉及包交付时, 核对 [NuGet 清单](../../scripts/pack-nuget.ps1) 或 [npm 包入口检查](../../frontend_libs/release.ps1). 用隔离的消费工程还原本次生成的本地包, 核实包版本/文件摘要和实际解析路径, 再编译并调用公开入口. 若仅验证源码引用, 单独标明包消费尚未验证.
3. 当任务涉及下游接入时, 在获准的目标应用验证受影响的真实路径. 若该应用仍引用其他版本, 报告两个版本和未验证的行为. 交付时按框架自测/包消费/应用回归分别列出版本和证据, 标明需要应用迁移的调用.
