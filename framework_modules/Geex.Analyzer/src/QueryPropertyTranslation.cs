#nullable enable

using System.Collections.Immutable;
using System.Linq;
using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Geex.Analyzer;

// Keep the expression and its direct dependencies together. A referenced getter may itself be a stored BSON field.
internal sealed class QueryPropertyTranslation(string? expression, string? reason, ImmutableArray<IPropertySymbol> dependencies)
{
    internal const string Registry = "MongoDB.Entities.GeneratedQueryExpressions";
    public string? Expression { get; } = expression;
    public string? Reason { get; } = reason;
    public ImmutableArray<IPropertySymbol> Dependencies { get; } = dependencies;

    internal static ExpressionSyntax? GetterExpression(PropertyDeclarationSyntax declaration)
    {
        var getter = declaration.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        return declaration.ExpressionBody?.Expression ?? getter?.ExpressionBody?.Expression ??
            (getter?.Body is { Statements.Count: 1 } block && block.Statements[0] is ReturnStatementSyntax statement
                ? statement.Expression : null);
    }

    public static QueryPropertyTranslation? Analyze(IPropertySymbol property, PropertyDeclarationSyntax declaration,
        SemanticModel model, CancellationToken cancellation)
    {
        var compilation = model.Compilation;
        if (property is not { IsStatic: false, IsIndexer: false, SetMethod: null,
                ContainingType: { TypeKind: TypeKind.Class } type } ||
            property.IsAbstract || property.Type.TypeKind == TypeKind.Error ||
            compilation.GetTypeByMetadataName("MongoDB.Entities.IEntityBase") is not { } entity ||
            !type.AllInterfaces.Contains(entity, SymbolEqualityComparer.Default) ||
            compilation.GetTypeByMetadataName(Registry) == null ||
            declaration.ContainsDiagnostics)
            return null;

        var body = GetterExpression(declaration);
        if (body == null && declaration.AccessorList?.Accessors.FirstOrDefault()?.Body == null) return null;
        if (body?.ContainsDirectives == true) return null;
        if (!Scalar(property.Type))
            return new(null, $"生成器不支持返回类型 '{property.Type.ToDisplayString()}'", []);
        if (body == null) return new(null, "getter 需要单个返回表达式", []);
        if (property.IsVirtual || property.IsOverride || property.RefKind != RefKind.None ||
            !Accessible(property) || type.IsGenericType || type.IsFileLocal)
            return new(null, "生成器无法静态绑定该属性", []);

        var references = ImmutableArray.CreateBuilder<IPropertySymbol>();
        string? reason = null;
        while (body is ParenthesizedExpressionSyntax parentheses) body = parentheses.Expression;
        if (model.GetConversion(body, cancellation).IsUserDefined)
            return new(null, "getter 返回值依赖自定义类型转换", []);
        var result = Render(model.GetOperation(body, cancellation));
        return new(result, reason, references.ToImmutable());

        bool Accessible(ISymbol member) => compilation.IsSymbolAccessibleWithin(member, compilation.Assembly);

        string? Render(IOperation? operation)
        {
            switch (operation)
            {
                case IPropertyReferenceOperation { Property: { IsIndexer: false, RefKind: RefKind.None } } access
                    when access.Instance is IInstanceReferenceOperation &&
                    access.Property.GetMethod is { } get && Accessible(get) && Scalar(access.Type) &&
                    access.Syntax is not MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax }:
                    if (access.Property.SetMethod == null) references.Add(access.Property);
                    return $"row.@{access.Property.Name}";

                case IPropertyReferenceOperation { Property: { IsStatic: true } value } when
                    value.GetMethod is { } get && Accessible(get) && IsEnumeration(value.Type) &&
                    SymbolEqualityComparer.Default.Equals(value.ContainingType, value.Type):
                    return $"{Name(value.ContainingType)}.@{value.Name}";

                case IFieldReferenceOperation { Field: { IsConst: true } field } when Accessible(field) && Scalar(field.Type):
                    return $"{Name(field.ContainingType)}.@{field.Name}";

                case ILiteralOperation { Syntax: LiteralExpressionSyntax literal } when
                    literal.IsKind(SyntaxKind.NullLiteralExpression) || Scalar(operation.Type):
                    return literal.Token.Text;

                case IConversionOperation conversion when conversion.Type != null && Accessible(conversion.Type) &&
                    SupportsConversion(conversion) &&
                    Render(conversion.Operand) is { } operand:
                    return conversion.IsImplicit ? operand : $"(({Name(conversion.Type)}){operand})";

                case IUnaryOperation { Syntax: PrefixUnaryExpressionSyntax unary } prefix when
                    unary.Kind() is SyntaxKind.LogicalNotExpression or SyntaxKind.UnaryMinusExpression &&
                    Render(prefix.Operand) is { } operand:
                    return $"({unary.OperatorToken.Text}{operand})";

                case IBinaryOperation { OperatorKind: BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide } scale
                    when IsDuration(scale.LeftOperand.Type) || IsDuration(scale.RightOperand.Type):
                    reason = "TimeSpan 乘除法无法保证与 CLR 相同的精度和舍入方式";
                    return null;

                case IBinaryOperation { Syntax: BinaryExpressionSyntax binary } pair when
                    binary.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression or
                        SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression or
                        SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression or
                        SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or
                        SyntaxKind.AddExpression or SyntaxKind.SubtractExpression or SyntaxKind.MultiplyExpression or
                        SyntaxKind.DivideExpression or SyntaxKind.ModuloExpression &&
                    Render(pair.LeftOperand) is { } left && Render(pair.RightOperand) is { } right:
                    return $"({left} {binary.OperatorToken.Text} {right})";

                case ICoalesceOperation coalesce when Render(coalesce.Value) is { } value &&
                    Render(coalesce.WhenNull) is { } fallback:
                    return $"({value} ?? {fallback})";

                case IConditionalOperation conditional when Render(conditional.Condition) is { } condition &&
                    Render(conditional.WhenTrue) is { } yes && Render(conditional.WhenFalse) is { } no:
                    return $"({condition} ? {yes} : {no})";

                default:
                    reason ??= operation switch
                    {
                        IInvocationOperation call => $"调用了方法 '{call.TargetMethod.Name}'",
                        IPropertyReferenceOperation member => $"引用了无法直接展开的属性 '{member.Property.Name}'",
                        IFieldReferenceOperation field => $"引用了非常量或不可访问的字段 '{field.Field.Name}'",
                        IConditionalAccessOperation => "使用了空条件访问",
                        IConversionOperation cast => $"无法安全转换 '{cast.Operand.Type}' 到 '{cast.Type}'",
                        _ => "getter 包含不支持的表达式"
                    };
                    return null;
            }
        }
    }

    internal static string Name(ISymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private static bool IsEnumeration(ITypeSymbol type) => type.AllInterfaces.Any(i =>
        i.Name == "IEnumeration" && i.ContainingNamespace.ToDisplayString() == "Geex");

    private static ITypeSymbol? Underlying(ITypeSymbol? type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] : type;

    private static bool IsDuration(ITypeSymbol? type) =>
        Underlying(type) is { Name: "TimeSpan" } value && Name(value) == "global::System.TimeSpan";

    private static bool SupportsConversion(IConversionOperation conversion)
    {
        var source = Underlying(conversion.Operand.Type);
        var target = Underlying(conversion.Type);
        if (conversion.Conversion.IsUserDefined || !Scalar(target)) return false;
        if (source == null) return conversion.Operand.ConstantValue is { HasValue: true, Value: null };
        if (!Scalar(source) || conversion.Operand.Type?.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            conversion.Type?.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T) return false;
        if (conversion.Conversion.IsImplicit || SymbolEqualityComparer.Default.Equals(source, target)) return true;
        return target?.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 &&
            source.SpecialType is SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;
    }

    private static bool Scalar(ITypeSymbol? type)
    {
        type = Underlying(type);
        if (type is INamedTypeSymbol { EnumUnderlyingType: { } storage }) type = storage;
        return type != null && (type.SpecialType is SpecialType.System_Boolean or SpecialType.System_String or
            SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or
            SpecialType.System_Decimal or SpecialType.System_Single or SpecialType.System_Double or
            SpecialType.System_DateTime || IsEnumeration(type) ||
            Name(type) is "global::System.DateTimeOffset" or "global::System.Guid" or "global::System.TimeSpan");
    }
}
