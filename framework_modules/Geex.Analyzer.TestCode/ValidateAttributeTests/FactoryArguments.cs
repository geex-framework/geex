using Geex.Validation;

namespace Geex.Analyzer.TestCode.ValidateAttributeTests;

public class FactoryArguments
{
    [Validate(nameof(ValidateRule.LengthMax), "编码过长")]
    [Validate("LengthRange", new object[] { 1 })]
    [Validate("LengthMax", new object[] { "ten" })]
    [Validate("LengthMax", new object[] { 10 })]
    [Validate("StrongPassword", new object[] { false })]
    public string Code { get; set; }
}
