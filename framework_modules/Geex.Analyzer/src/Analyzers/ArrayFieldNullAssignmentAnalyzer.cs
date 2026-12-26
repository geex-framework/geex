using System.Collections.Immutable;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Geex.Analyzer.Analyzers
{
    /// <summary>
    /// GEEX008：多选枚举数组存储守卫（2026-12-26 用户拍板"必须编译报错才能杜绝"）。
    /// 实体（Geex Entity/IEntity 派生/ITenantFilteredEntity）及其内嵌 Data 记录的数组/List<string> 属性
    /// 禁止赋 null——空必须存 []。背景实证：稀疏数组字段（null/缺失）会让 Geex 把 LINQ list.Contains 翻译成的
    /// $expr $in[value, field] 对整个聚合报 "$in requires an array"（AI 查询工具链崩溃，12-26 投前工具实证）。
    /// 覆盖：直接赋值、对象初始化器、三目（作为以上两者的右值时）。局部变量/请求 DTO 不在拦截范围。
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class ArrayFieldNullAssignmentAnalyzer : DiagnosticAnalyzer
    {
        public const string DiagnosticId = "GEEX008";

        public static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
            DiagnosticId,
            "多选枚举数组禁止存 null",
            "实体数组字段 '{0}' 被赋 null——空必须存 []：null 会让 Geex 查询翻译的 $expr $in 在缺失/非数组文档上抛 '$in requires an array' 致聚合崩溃",
            "Storage",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: "多选枚举（数组/List<string>）未填未选时存储为空数组 []，禁止 null。覆盖直接赋值/对象初始化器/三目右值；局部变量与请求 DTO 不拦截。测试工程可用 .editorconfig 关闭。");

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSyntaxNodeAction(AnalyzeAssignment, SyntaxKind.SimpleAssignmentExpression);
        }

        private static void AnalyzeAssignment(SyntaxNodeAnalysisContext context)
        {
            var assignment = (AssignmentExpressionSyntax)context.Node;
            var target = assignment.Left;
            var value = assignment.Right;

            // 右值为 null 字面量，或三目含 null 臂（`X = cond ? null : arr` / `X = cond ? arr : null`）
            var assignsNull = value.IsKind(SyntaxKind.NullLiteralExpression)
                || (value is ConditionalExpressionSyntax c
                    && (c.WhenTrue.IsKind(SyntaxKind.NullLiteralExpression) || c.WhenFalse.IsKind(SyntaxKind.NullLiteralExpression)));
            if (!assignsNull) return;

            var symbol = context.SemanticModel.GetSymbolInfo(target).Symbol;
            if (symbol is not IPropertySymbol and not IFieldSymbol) return;
            var memberType = symbol is IPropertySymbol p ? p.Type : ((IFieldSymbol)symbol).Type;
            if (!IsStringCollectionType(memberType)) return;
            var containing = symbol.ContainingType;
            if (containing == null || !IsEntityLike(containing)) return;

            context.ReportDiagnostic(Diagnostic.Create(Rule, assignment.GetLocation(), target.ToString()));
        }

        private static bool IsStringCollectionType(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol array) return array.ElementType.SpecialType == SpecialType.System_String;
            if (type is INamedTypeSymbol named && named.IsGenericType && named.TypeArguments.Length == 1
                && named.TypeArguments[0].SpecialType == SpecialType.System_String)
            {
                var name = named.Name;
                return name is "List" or "IList" or "IReadOnlyList" or "ICollection" or "IReadOnlyCollection" or "HashSet" or "Collection";
            }
            return false;
        }

        private static bool IsEntityLike(INamedTypeSymbol type)
        {
            foreach (var i in type.AllInterfaces)
            {
                if (i.Name is "IEntity" or "IEntityBase" or "ITenantFilteredEntity" or "IAggregateRoot" or "IEntity`1") return true;
            }
            for (var b = type.BaseType; b != null; b = b.BaseType)
            {
                if (b.Name is "Entity" or "IEntity" or "IEntityBase" || b.Name.StartsWith("Entity`")) return true;
            }
            // 内嵌 Data 记录（实体数据快照：XxxData）——规范化器赋值的主要落点
            if (type.Name.EndsWith("Data") && type.TypeKind == TypeKind.Struct || type.Name.EndsWith("Data") && type.IsRecord) return true;
            return false;
        }
    }
}
