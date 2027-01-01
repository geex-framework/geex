using Geex.Gql.Types.Scalars;
using Geex.Validation;

namespace Geex.Tests.UnitTests;

public sealed class ValidationRuleTests
{
    [Fact]
    public void RuleKeyResolvesGenericBoundsWithoutPreviousRegistration()
    {
        var rule = new ValidateAttribute(nameof(ValidateRule.Range), [31, 79]).ToDirective().Rule;
        Assert.NotEqual(ValidationResult.Success, rule.Validate(30));
        Assert.Equal(ValidationResult.Success, rule.Validate(79));
    }

    [Fact]
    public void RuleKeyAppliesOptionalDefaults()
    {
        var rule = new ValidateAttribute(nameof(ValidateRule.StrongPassword)).ToDirective().Rule;
        Assert.NotEqual(ValidationResult.Success, rule.Validate("abcdefgh"));
        Assert.Equal(ValidationResult.Success, rule.Validate("Abcdef1!"));
    }

    [Fact]
    public void RuleKeyDecodesEscapedJsonStrings()
    {
        var rule = new ValidateAttribute(nameof(ValidateRule.Regex), [@"^\d{2}&\d{2}$"]).ToDirective().Rule;
        Assert.NotEqual(ValidationResult.Success, rule.Validate("11-22"));
        Assert.Equal(ValidationResult.Success, rule.Validate("11&22"));
    }

    [Fact]
    public void CompositeDirectivesKeepCommasAndParenthesesInsideRegexArguments()
    {
        var code = ValidateRule.Regex(@"^[A-Z]{2,8}$") & ValidateRule.LengthMax(6);
        var rule = new ValidateDirective((code | ValidateRule.Regex(@"^\(other,\)$")).RuleKey).Rule;
        Assert.Equal(ValidationResult.Success, rule.Validate("GEEX"));
        Assert.Equal(ValidationResult.Success, rule.Validate("(other,)"));
        Assert.NotEqual(ValidationResult.Success, rule.Validate("ABCDEFG"));
        Assert.NotEqual(ValidationResult.Success, rule.Validate("a"));
    }

    [Fact]
    public void CompositeDirectivesRebuildArrayArgumentsWithoutFactoryRegistration()
    {
        const string key = """And(FileExtension?[".jpg",".png"],LengthMax?12)""";
        var rule = new ValidateDirective(key).Rule;
        Assert.Equal(key, (ValidateRule.FileExtension([".jpg", ".png"]) & ValidateRule.LengthMax(12)).RuleKey);
        Assert.Equal(ValidationResult.Success, rule.Validate("photo.png"));
        Assert.NotEqual(ValidationResult.Success, rule.Validate("photo.exe"));
        Assert.NotEqual(ValidationResult.Success, rule.Validate("very-long-name.jpg"));
    }

    [Fact]
    public void RuleKeyBindsOptionalArgumentsFromTheFactory()
    {
        var rule = new ValidateAttribute(nameof(ValidateRule.StrongPassword), [false]).ToDirective().Rule;
        Assert.Equal(ValidationResult.Success, rule.Validate("abcdef1!"));
        Assert.NotEqual(ValidationResult.Success, rule.Validate("abcdef12"));
    }

    [Theory]
    [InlineData("13800138000\n")]
    [InlineData("1380013800１")]
    public void ChinesePhoneRuleMatchesGraphQlScalar(string phone)
    {
        Assert.False(ChinesePhoneNumberType.IsValid(phone));
        Assert.NotEqual(ValidationResult.Success, ValidateRule.ChinesePhone().Validate(phone));
    }

    [Fact]
    public void DirectAndAttributedRangesUseTheSameKeyAcrossNumericTypes()
    {
        var integers = ValidateRule.Range(42, 85);
        var decimals = ValidateRule.Range(42m, 85m);
        Assert.Equal(integers.RuleKey, decimals.RuleKey);
        var rule = new ValidateAttribute(integers.RuleKey).ToDirective().Rule;
        Assert.Equal(ValidationResult.Success, rule.Validate(85));
        Assert.Equal(ValidationResult.Success, rule.Validate(42.1m));
        Assert.NotEqual(ValidationResult.Success, rule.Validate(41.9m));
        Assert.NotEqual(ValidationResult.Success, rule.Validate(41));
    }

    [Fact]
    public void ListRulesPreserveTheDifferenceBetweenNullAndAnEmptyList()
    {
        var required = new ValidateAttribute(nameof(ValidateRule.ListNotEmpty)).ToDirective().Rule;
        var minimum = new ValidateAttribute(nameof(ValidateRule.ListSizeMin), [2]).ToDirective().Rule;

        Assert.NotEqual(ValidationResult.Success, required.Validate(null!));
        Assert.NotEqual(ValidationResult.Success, required.Validate(Array.Empty<string>()));
        Assert.Equal(ValidationResult.Success, minimum.Validate(null!));
        Assert.NotEqual(ValidationResult.Success, minimum.Validate(Array.Empty<string>()));
        Assert.Equal(ValidationResult.Success, minimum.Validate(new[] { 1, 2 }));
    }

    [Fact]
    public void ListRulesCachePerElementType()
    {
        var strings = ValidateRule.ListNotEmpty<string>();
        var numbers = ValidateRule.ListNotEmpty<int>();
        Assert.NotEqual(ValidationResult.Success, strings.Validate([]));
        Assert.Equal(ValidationResult.Success, numbers.Validate([1]));
        Assert.Same(strings, ValidateRule.ListNotEmpty<string>());
        Assert.Same(numbers, ValidateRule.ListNotEmpty<int>());
    }
}
