using System.Threading.Tasks;
using Geex.Analyzer.Analyzers;
using Xunit;
using Microsoft.CodeAnalysis.Testing;

namespace Geex.Analyzer.Tests
{
    using AnalyzerVerifier = ProjectBasedAnalyzerVerifier<BannedMediatRAnalyzer>;

    /// <summary>
    /// BannedMediatRAnalyzer 的测试类
    /// 使用 Geex.Analyzer.TestCode 项目中的真实代码进行测试
    /// </summary>
    public class BannedMediatRAnalyzerTests
    {
        [Fact]
        public async Task UsingMediatRNamespace_ShouldReportDiagnostic()
        {
            // 测试使用 MediatR 命名空间应该报告 GEEX001 诊断
            var expected = new DiagnosticResult(BannedMediatRAnalyzer.MediatRUsageRule)
                .WithSpan(3, 1, 3, 15)
                .WithArguments("MediatR");

            await AnalyzerVerifier.VerifyAnalyzerAsync("MediatRTests/UsingMediatRNamespace.cs", expected);
        }

        [Fact]
        public async Task UsingBannedMediatRTypes_ShouldReportDiagnostics()
        {
            // 测试使用被禁止的 MediatR 类型应该报告 GEEX002 诊断
            var expectedDiagnostics = new[]
            {
                // IMediator 字段声明
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.IMediator", "MediatX.IMediator"),

                // IMediator 构造函数参数
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.IMediator", "MediatX.IMediator"),

                // IRequest 接口实现
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.IRequest", "MediatX.IRequest"),

                // IRequestHandler 接口实现
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.IRequestHandler", "MediatX.IRequestHandler"),

                // INotification 接口实现
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.INotification", "MediatX.IEvent"),

                // INotificationHandler 接口实现
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.INotificationHandler", "MediatX.IEventHandler")
            };

            await AnalyzerVerifier.VerifyAnalyzerAsync("MediatRTests/UsingBannedMediatRTypes.cs", expectedDiagnostics);
        }

        [Fact]
        public async Task UsingMediatXTypes_ShouldNotReportDiagnostics()
        {
            // 测试正确使用 MediatX 命名空间和类型不应该报告任何诊断
            await AnalyzerVerifier.VerifyNoAnalyzerDiagnosticsAsync("MediatRTests/UsingMediatXTypes.cs");
        }

        [Fact]
        public async Task EmptyFile_ShouldNotReportDiagnostics()
        {
            // 测试空文件或不包含 MediatR 相关代码的文件不应该报告诊断
            await AnalyzerVerifier.VerifyNoAnalyzerDiagnosticsAsync("MediatRTests/EmptyFile.cs");
        }

        [Fact]
        public async Task ComplexMediatRUsage_ShouldReportMultipleDiagnostics()
        {
            // 测试复杂的 MediatR 使用场景应该报告多个诊断
            var expectedDiagnostics = new[]
            {
                // using MediatR; 语句
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRUsageRule)
                    .WithArguments("MediatR"),

                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.IMediator", "MediatX.IMediator"),
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.IMediator", "MediatX.IMediator"),
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.IRequest", "MediatX.IRequest"),
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.IRequestHandler", "MediatX.IRequestHandler"),
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.INotification", "MediatX.IEvent"),
                new DiagnosticResult(BannedMediatRAnalyzer.MediatRTypeUsageRule)
                    .WithArguments("MediatR.INotificationHandler", "MediatX.IEventHandler")
            };

            await AnalyzerVerifier.VerifyAnalyzerAsync("MediatRTests/ComplexMediatRUsage.cs", expectedDiagnostics);
        }
    }
}
