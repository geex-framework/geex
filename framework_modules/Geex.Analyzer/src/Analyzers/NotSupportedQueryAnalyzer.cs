using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Geex.Analyzer.Analyzers
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class NotSupportedQueryAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor NotSupportedQueryExpressionRule = new DiagnosticDescriptor(
            "GEEX003",
            "不支持的查询表达式",
            "在MongoDB查询中不支持使用方法 '{0}'。{1}",
            "Query",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "某些方法在MongoDB查询表达式中不受支持，会导致运行时异常。");

        public static readonly DiagnosticDescriptor NotSupportedPropertyRule = new DiagnosticDescriptor(
            "GEEX004",
            "不支持的查询属性访问",
            "在MongoDB查询中不支持访问属性 '{0}'。{1}",
            "Query",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "某些属性在MongoDB查询表达式中不受支持，会导致运行时异常。");

        public static readonly DiagnosticDescriptor NotSupportedDateTimePropertyInMatchRule = new DiagnosticDescriptor(
            "GEEX005",
            "查询条件包含不支持的日期属性",
            "Geex 无法将查询条件中的日期属性 '{0}' 翻译为 MongoDB 表达式",
            "Query",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            description: "Where 和 WhereIf 中的实体日期属性应使用 Geex 支持的 MongoDB 日期表达式.");

        // 不支持的方法名称映射到建议信息
        private static readonly ImmutableDictionary<string, string> UnsupportedMethods =
            ImmutableDictionary.CreateRange(new[]
            {
                new KeyValuePair<string, string>("GetHashCode", "GetHashCode方法在MongoDB查询中不受支持"),
                new KeyValuePair<string, string>("ToString", "在查询中避免使用ToString，建议在查询结果上调用"),
                new KeyValuePair<string, string>("GetType", "GetType方法在MongoDB查询中不受支持"),
                new KeyValuePair<string, string>("Equals", "对于字段比较，请使用==运算符代替Equals方法"),
                new KeyValuePair<string, string>("ReferenceEquals", "ReferenceEquals在MongoDB查询中不受支持"),
                // 字符串方法限制（在Where子句中）
                new KeyValuePair<string, string>("ToCharArray", "ToCharArray方法在Where子句中不受支持"),
                new KeyValuePair<string, string>("Insert", "Insert方法在Where子句中不受支持"),
                new KeyValuePair<string, string>("Remove", "Remove方法在Where子句中不受支持"),
                new KeyValuePair<string, string>("PadLeft", "PadLeft方法在Where子句中不受支持"),
                new KeyValuePair<string, string>("PadRight", "PadRight方法在Where子句中不受支持"),
                // DateTime方法限制（在Where子句中）
                new KeyValuePair<string, string>("ToShortDateString", "DateTime.ToShortDateString在Where子句中不受支持"),
                new KeyValuePair<string, string>("ToLongDateString", "DateTime.ToLongDateString在Where子句中不受支持"),
                new KeyValuePair<string, string>("ToShortTimeString", "DateTime.ToShortTimeString在Where子句中不受支持"),
                new KeyValuePair<string, string>("ToLongTimeString", "DateTime.ToLongTimeString在Where子句中不受支持"),
                // Math方法在Where子句中的限制
                new KeyValuePair<string, string>("IEEERemainder", "Math.IEEERemainder在Where子句中不受支持"),
                new KeyValuePair<string, string>("BigMul", "Math.BigMul在Where子句中不受支持"),
                new KeyValuePair<string, string>("DivRem", "Math.DivRem在Where子句中不受支持"),
            });

        // 在特定类型上不支持的属性
        private static readonly ImmutableDictionary<string, ImmutableArray<string>> UnsupportedProperties =
            ImmutableDictionary.CreateRange(new[]
            {
                new KeyValuePair<string, ImmutableArray<string>>("System.String",
                    ImmutableArray.Create("Length")), // 仅在$match阶段不支持
                new KeyValuePair<string, ImmutableArray<string>>("System.DateTime",
                    ImmutableArray.Create("Ticks", "TimeOfDay", "Kind")), // Ticks和TimeOfDay在任何地方都不支持，Kind在$match阶段不支持
                new KeyValuePair<string, ImmutableArray<string>>("System.DateTimeOffset",
                    ImmutableArray.Create("Ticks", "TimeOfDay", "Offset", "LocalDateTime", "UtcDateTime")),
                new KeyValuePair<string, ImmutableArray<string>>("System.TimeSpan",
                    ImmutableArray.Create("Days", "Hours", "Minutes", "Seconds", "Milliseconds")) // 这些在某些上下文中不支持
            });

        // Where 和 Select 共用 MongoPipeline.BuildMongoSelectExpression.
        private static readonly ImmutableHashSet<string> SupportedDateTimeProperties =
            ImmutableHashSet.Create("Year", "Month", "Day", "Hour", "Minute", "Second", "Millisecond", "DayOfWeek", "DayOfYear", "Date");

        // 支持的TimeSpan属性（在Select中支持）
        private static readonly ImmutableHashSet<string> SupportedTimeSpanProperties =
            ImmutableHashSet.Create("Ticks", "TotalMilliseconds", "TotalSeconds", "TotalMinutes", "TotalHours", "TotalDays");

        // Where子句中有参数限制的字符串方法
        private static readonly ImmutableHashSet<string> StringMethodsWithParameterConstraints =
            ImmutableHashSet.Create("StartsWith", "EndsWith", "Contains");

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(NotSupportedQueryExpressionRule, NotSupportedPropertyRule,
                NotSupportedDateTimePropertyInMatchRule, QueryPropertyDiagnostics.Rule);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationStartAction(start =>
            {
                var execution = new QueryExecution(start.Compilation);
                var computed = new QueryPropertyDiagnostics(start.Compilation);
                start.RegisterOperationAction(c => AnalyzeQuery(c, execution, computed), OperationKind.Invocation);
            });
        }

        private static void AnalyzeQuery(OperationAnalysisContext context, QueryExecution execution, QueryPropertyDiagnostics computed)
        {
            var call = (IInvocationOperation)context.Operation;
            if (call.TargetMethod.Name == "Field")
            {
                computed.CheckField(context, call, execution);
                return;
            }
            if (!execution.IsProviderCall(call, context.CancellationToken)) return;

            var predicate = call.TargetMethod.Name is "Where" or "WhereIf" or "Any" or "All" or "Count" or "LongCount"
                or "First" or "FirstOrDefault" or "Single" or "SingleOrDefault" or "Last" or "LastOrDefault";
            foreach (var argument in call.Arguments)
            {
                if (execution.Selector(argument, context.CancellationToken) is not { } lambda) continue;
                var use = QueryExecution.Unwrap(argument.Value) == lambda ? null : argument.Value.Syntax.GetLocation();
                foreach (var parameter in lambda.Symbol.Parameters.Where(p => execution.IsEntity(p.Type)))
                {
                    foreach (var operation in lambda.Body.Descendants())
                    {
                        if (operation is IInvocationOperation method)
                            CheckMethod(context, method, parameter, predicate);
                        else if (operation is IPropertyReferenceOperation property)
                        {
                            if (property.Instance != null &&
                                QueryExecution.Unwrap(property.Instance) is IParameterReferenceOperation source &&
                                SymbolEqualityComparer.Default.Equals(source.Parameter, parameter))
                                computed.Check(context, property, call.TargetMethod.Name, use);
                            CheckProperty(context, property, parameter, predicate);
                        }
                    }
                }
            }
        }

        private static bool DependsOn(IOperation operation, IParameterSymbol parameter) =>
            operation != null && operation.DescendantsAndSelf().OfType<IParameterReferenceOperation>()
                .Any(reference => SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter));

        private static void CheckMethod(OperationAnalysisContext context, IInvocationOperation call,
            IParameterSymbol parameter, bool predicate)
        {
            var method = call.TargetMethod;
            var name = method.Name;
            var receiver = method.ContainingType.SpecialType;
            if (receiver == SpecialType.System_DateTime && name is "AddMonths" or "AddYears" &&
                DependsOn(call, parameter))
            {
                ReportDiagnostic(context, NotSupportedQueryExpressionRule, call.Syntax.GetLocation(), name,
                    "请在查询外计算日期边界, 或取回日期后按日历计算");
            }
            else if (UnsupportedMethods.TryGetValue(name, out var suggestion) && DependsOn(call.Instance ?? call, parameter))
            {
                ReportDiagnostic(context, NotSupportedQueryExpressionRule, call.Syntax.GetLocation(), name, suggestion);
            }
            else if (predicate && receiver == SpecialType.System_String &&
                     StringMethodsWithParameterConstraints.Contains(name) && call.Arguments.Length > 0 &&
                     DependsOn(call.Arguments[0], parameter))
            {
                ReportDiagnostic(context, NotSupportedQueryExpressionRule, call.Syntax.GetLocation(),
                    $"string.{name}", $"在Where子句中，{name}只支持常量字符串参数");
            }
        }

        private static void CheckProperty(OperationAnalysisContext context, IPropertyReferenceOperation access,
            IParameterSymbol parameter, bool predicate)
        {
            var name = access.Property.Name;
            var type = access.Property.ContainingType.ToDisplayString();
            if (IsPropertySupportedInCurrentContext(type, name, predicate)) return;
            if (predicate && IsDateTimeType(type) && DependsOn(access.Instance, parameter))
            {
                ReportDiagnostic(context, NotSupportedDateTimePropertyInMatchRule, access.Syntax.GetLocation(), $"{type}.{name}");
                return;
            }

            // Report just Offset in timestamp.Offset.Hours.
            if (predicate && access.Instance is IPropertyReferenceOperation parent &&
                IsDateTimeType(parent.Property.ContainingType.ToDisplayString())) return;
            if (UnsupportedProperties.TryGetValue(type, out var properties) && properties.Contains(name) &&
                DependsOn(access.Instance, parameter))
            {
                ReportDiagnostic(context, NotSupportedPropertyRule, access.Syntax.GetLocation(),
                    $"{type}.{name}", GetPropertySuggestion(type, name));
            }
        }

        private static bool IsPropertySupportedInCurrentContext(string typeName, string propertyName, bool isInWhere)
        {
            // String.Length只在$match阶段不支持
            if (typeName == "System.String" && propertyName == "Length" && !isInWhere)
                return true;

            if (typeName == "System.DateTime" && SupportedDateTimeProperties.Contains(propertyName))
                return true;

            // TimeSpan属性在Select中的支持情况
            if (typeName == "System.TimeSpan" && !isInWhere && SupportedTimeSpanProperties.Contains(propertyName))
                return true;

            return false;
        }

        /// <summary>
        /// 统一的诊断报告方法
        /// </summary>
        private static void ReportDiagnostic(OperationAnalysisContext context, DiagnosticDescriptor rule,
            Location location, params object[] messageArgs)
        {
            var diagnostic = Diagnostic.Create(rule, location, messageArgs);
            context.ReportDiagnostic(diagnostic);
        }

        private static string GetPropertySuggestion(string typeName, string propertyName)
        {
            return (typeName, propertyName) switch
            {
                ("System.String", "Length") => "在$match阶段不支持String.Length，考虑使用聚合管道或在Select阶段使用",
                _ when typeName.Contains("DateTime") && (propertyName == "Ticks" || propertyName == "TimeOfDay") =>
                    "Ticks和TimeOfDay属性在MongoDB查询中不受支持，考虑使用支持的日期属性如Year, Month, Day等",
                _ when typeName.Contains("DateTime") && propertyName == "Kind" =>
                    "在$match阶段不支持DateTime.Kind属性，考虑在Select阶段使用",
                _ when typeName == "System.DateTimeOffset" && (propertyName == "Offset" || propertyName == "LocalDateTime" || propertyName == "UtcDateTime") =>
                    "在$match阶段不支持此DateTimeOffset属性，考虑使用聚合管道",
                ("System.TimeSpan", _) => "部分TimeSpan属性在某些上下文中不受支持，建议使用Ticks或Total*属性",
                _ => "此属性在MongoDB查询中不受支持"
            };
        }

        private static bool IsDateTimeType(string typeName) =>
            typeName == "System.DateTime" || typeName == "System.DateTimeOffset";
    }
}
