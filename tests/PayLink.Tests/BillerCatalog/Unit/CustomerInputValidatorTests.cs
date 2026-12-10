using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;

namespace PayLink.Tests.BillerCatalog.Unit;

public sealed class CustomerInputValidatorTests
{
    private readonly CustomerInputValidator _validator = new();

    [Fact]
    public void Missing_required_value_is_reported_but_optional_empty_value_is_allowed()
    {
        var required = CreateField("Account number", "Text", "Required");
        var optional = CreateField("Nickname", "Text", "Optional");

        var errors = _validator.Validate([required, optional], new Dictionary<string, string>());

        Assert.Equal(["Account number is required."], errors);
    }

    [Fact]
    public void Customer_input_field_names_are_matched_case_insensitively()
    {
        var field = CreateField("Account number", "Text", "Required");

        var errors = _validator.Validate(
            [field],
            new Dictionary<string, string> { ["ACCOUNT NUMBER"] = "value" });

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("Number", "", "12x", "Account number must contain digits only.")]
    [InlineData("Text", "Digits only", "12x", "Account number must contain digits only.")]
    public void Digit_rules_reject_non_digit_input(
        string type,
        string validationRule,
        string value,
        string expectedError)
    {
        var field = CreateField("Account number", type, validationRule);

        var errors = _validator.Validate(
            [field],
            new Dictionary<string, string> { ["Account number"] = value });

        Assert.Equal([expectedError], errors);
    }

    [Fact]
    public void Letters_only_rule_rejects_non_letters_and_non_whitespace()
    {
        var field = CreateField("Full name", "Text", "Letters only");

        var errors = _validator.Validate(
            [field],
            new Dictionary<string, string> { ["Full name"] = "Alex 1" });

        Assert.Equal(["Full name must contain letters only."], errors);
    }

    [Theory]
    [InlineData("exactly 4 digits", "123", "Account number must contain exactly 4 digits.")]
    [InlineData("minimum length 4", "123", "Account number must contain at least 4 characters.")]
    [InlineData("maximum length 4", "12345", "Account number must contain at most 4 characters.")]
    public void Length_rules_report_the_existing_validation_message(
        string validationRule,
        string value,
        string expectedError)
    {
        var field = CreateField("Account number", "Text", validationRule);

        var errors = _validator.Validate(
            [field],
            new Dictionary<string, string> { ["Account number"] = value });

        Assert.Equal([expectedError], errors);
    }

    private static RequiredField CreateField(string label, string type, string validationRule) =>
        new()
        {
            Id = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(),
            Label = label,
            Type = type,
            ValidationRule = validationRule
        };
}
