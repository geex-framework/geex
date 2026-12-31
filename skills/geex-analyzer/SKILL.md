---
name: geex-analyzer
description: 维护 Geex.Analyzer 的 Roslyn 诊断/CodeFix/增量源生成器, 排查 GEEX 误报漏报或生成方法缺失, 核验测试夹具和 NuGet 消费工程实际加载的分析器.
---

# Geex Analyzer

## 定位实际执行的规则

从一段可复现的 C# 调用和编译结果出发. 记录项目/目标框架/诊断文本与位置, 或缺失的生成符号. 对照 [Analyzer 工程](../../framework_modules/Geex.Analyzer/src/Geex.Analyzer.csproj) 和调用工程的引用, 核实本次编译加载的分析器路径及版本.

- `GEEX001` 和 `GEEX002` 提示 MediatX 命名空间和类型用法, 默认级别为 Info. `GEEX003` 至 `GEEX005` 见[查询分析器](../../framework_modules/Geex.Analyzer/src/Analyzers/NotSupportedQueryAnalyzer.cs). 核对 `GEEX005` 时, 将 [ORM 的日期表达式](../../framework_modules/Geex.MongoDB.Entities/README.md#geex-query-expressions) 与 [Where/Select 对照夹具](../../framework_modules/Geex.Analyzer.TestCode/QueryTests/SupportedDateTimeProperty.cs) 一起验证.
- `GEEX011` 见 [Optional 赋值规则](../../framework_modules/Geex.Analyzer/src/Analyzers/OptionalAssignmentAnalyzer.cs) 和 [CodeFix](../../framework_modules/Geex.Analyzer/src/CodeFixProviders/OptionalAssignmentCodeFixProvider.cs). 该规则只检查方法体顶层首次直接读取参数属性的 `Value` 并赋给属性的写法. 当业务允许省略字段时, 使用修复添加 `HasValue` 条件.
- `GEEX008` 见[校验规则](../../framework_modules/Geex.Analyzer/src/Analyzers/ValidateAttributeAnalyzer.cs), `GEEX009` 和 `GEEX010` 见[权限声明规则](../../framework_modules/Geex.Analyzer/src/Analyzers/PermissionStringAnalyzer.cs). 升级到 v11 时按规则含义更新诊断抑制和严重性配置.
- 当诊断标题是 `Invalid permission string format` 时, 按 Roslyn 绑定的构造函数和参数追踪 `this`/`base` 链上 `value` 的最终键值. 按[权限夹具](../../framework_modules/Geex.Analyzer.TestCode/PermissionTests)和[诊断用例](../../framework_modules/Geex.Analyzer.Tests/PermissionStringAnalyzerTests.cs)对照合法声明与重复前缀, 若插值依赖运行时调用, 则应从实际宿主的 Schema 核实权限键. GEEX009 只检查编译时可以完整确定的键.
- `GEEX012` 见[计算属性诊断](../../framework_modules/Geex.Analyzer/src/Analyzers/QueryPropertyDiagnostics.cs). 与 GEEX003-005 一起核对[查询来源](../../framework_modules/Geex.Analyzer/src/Analyzers/QueryExecution.cs). 用[真实调用夹具](../../framework_modules/Geex.Analyzer.TestCode/QueryTests/ComputedPropertyQueries.cs)区分 Queryable/内存集合和筛选/排序 Field. 对照[回归用例](../../framework_modules/Geex.Analyzer.Tests/QueryAnalyzerTests.cs)验证[修复器](../../framework_modules/Geex.Analyzer/src/CodeFixProviders/QueryPropertyCodeFixProvider.cs)仅对直接筛选属性提供 PostFilterField, 应用后复查绑定及保留的链式配置.
- 当定位其他诊断时, 在 [Analyzers](../../framework_modules/Geex.Analyzer/src/Analyzers) 中核对实际启用的 `DiagnosticAnalyzer`/`SupportedDiagnostics` 和注册回调. 沿语法节点追到语义模型解析的类型/成员, 用同名但不适用的符号检验误报.

## 按产物选择验证方式

**诊断**. 在 [TestCode](../../framework_modules/Geex.Analyzer.TestCode) 放最小触发样例和合法对照, 从 [Tests](../../framework_modules/Geex.Analyzer.Tests) 用 [ProjectBasedAnalyzerVerifier](../../framework_modules/Geex.Analyzer.Tests/ProjectBasedAnalyzerVerifier.cs) 读取相对路径. 核对诊断 ID/级别/参数和数量. 位置影响修复或高亮时显式断言范围, [GeexVerifier](../../framework_modules/Geex.Analyzer.Tests/GeexVerifier.cs) 允许省略位置. 夹具从测试工作目录向上找 `*.sln`, 使用自定义输出目录时检查它能否找到同级的 `Geex.Analyzer.TestCode`.

**代码修复**. 从实际诊断追到 `FixableDiagnosticIds`/诊断属性/定位范围. 例如 [GEEX007](../../framework_modules/Geex.Analyzer/src/Analyzers/AutoBatchLoadDependsOnAnalyzer.cs) 通过 `NavigationPropertyName` 将导航名交给 [修复器](../../framework_modules/Geex.Analyzer/src/CodeFixProviders/AutoBatchLoadDependsOnCodeFixProvider.cs). 当导航在 `LazyQuery` 后接排序时, 分析器应保留对其他计算属性读取该导航的检查. 同时验证[应报与免报](../../framework_modules/Geex.Analyzer.Tests/AutoBatchLoadDependsOnAnalyzerTests.cs)和[修复后源码](../../framework_modules/Geex.Analyzer.Tests/AutoBatchLoadDependsOnCodeFixProviderTests.cs). 对多处命中核对只改目标成员, 再次分析确认目标诊断消失且未重复添加特性.

**增量生成器**. 从输入类型追到 `AddSource` 的文件名和公开符号, 对照本次生成源码, 并在消费工程编译实际调用. 分析器夹具会跳过部分生成代码检查, 仅跑诊断用例无法证明生成结果可用.

| 生成器 | 开发者应核对的输入与输出 |
| --- | --- |
| [IUnitOfWorkCreateMethodGenerator](../../framework_modules/Geex.Analyzer/src/SourceGenerator/IUnitOfWorkCreateMethodGenerator.cs) | 对照 Entity 继承链/公开实例构造函数/末参 `IUnitOfWork` 与生成的 `Create` 重载. 变更类型收集时覆盖 partial 和不同命名空间下的同名类型, 检查缺失或重复生成. |
| [EnumerationConstantsGenerator](../../framework_modules/Geex.Analyzer/src/SourceGenerator/EnumerationConstantsGenerator.cs) | 对照 Enumeration 派生类型/返回自身类型的公开静态属性/可提取的值和生成的 `Enumerations` 常量. 变更提取逻辑时验证字面量/常量引用与不符合条件的成员. |
| [QueryPropertyGenerator](../../framework_modules/Geex.Analyzer/src/SourceGenerator/QueryPropertyGenerator.cs) | 从[共用翻译分析](../../framework_modules/Geex.Analyzer/src/QueryPropertyTranslation.cs)追到 `Geex.QueryProperties.g.cs`. 对照[生成测试](../../framework_modules/Geex.Analyzer.Tests/QueryPropertyGeneratorTests.cs)验证生成内容和编译, 再核对 GEEX012 对间接依赖/循环/BSON 映射的判断. 当新增标量运算时, 在[真实数据库](../../framework_modules/Geex.MongoDB.Entities/test/TestQueryScalarArithmetic.cs)对照可空日期/偏移日期/TimeSpan 单位和浮点常量. 用[可空运算测试](../../framework_modules/Geex.MongoDB.Entities/test/TestNullableArithmetic.cs)区分缺失字段与显式空值, 并对照 `uint` 和 `uint?` 整除的 getter 结果. 对不支持的转换或时长运算, 同时断言不生成表达式和查询使用处出现 Warning. |

## 执行与交付

从仓库根使用 PowerShell 7. 下例运行分析器测试工程, 命令自带构建. 聚焦特定规则时按实际测试类选择筛选式, 核对发现数和执行数.

```powershell
$results = ".test-evidence/$([guid]::NewGuid().ToString('N'))/runner/analyzer"
dotnet test ./framework_modules/Geex.Analyzer.Tests/Geex.Analyzer.Tests.csproj -c Release --logger trx --results-directory $results
if ($LASTEXITCODE) { throw 'Analyzer 构建或测试失败' }
```

当变更涉及包交付或加载问题时, 开发者应检查本次 `.nupkg` 的 `analyzers/dotnet/cs/Geex.Analyzer.dll` 与构建产物是否一致. 使用隔离消费工程显式引用本次包版本, 核对还原结果和编译器的 `/analyzer:` 输入, 再用触发样例及合法对照重验.

[测试工程](../../framework_modules/Geex.Analyzer.Tests/Geex.Analyzer.Tests.csproj) 直接引用源码工程, 内置扩展由 [Directory.Build.props](../../framework_modules/Directory.Build.props) 加载源码工程. [生成的业务模块](../../frontend_libs/geex-module-schematics/README.md#生成业务模块和追加字段) 跟随宿主的框架引用方式. 模板默认使用配套 NuGet 包. 当 `server/Directory.Build.targets` 将包引用切换到 `server/geex` 源码时, 开发者应核对编译器的 `/analyzer:` 只加载一份对应的源码构建产物. 分开报告诊断/修复/生成调用和包加载的实测范围.
