using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.Application.Exceptions;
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
    [InlineData("min length 4", "123", "Account number must contain at least 4 characters.")]
    [InlineData("exactly 4 digits", "123", "Account number must contain exactly 4 digits.")]
    [InlineData("minimum length 4", "123", "Account number must contain at least 4 characters.")]
    [InlineData("max length 4", "12345", "Account number must contain at most 4 characters.")]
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

    [Theory]
    [InlineData(null)]
    [InlineData("exactly digits")]
    [InlineData("exactly 4.5 digits")]
    [InlineData("minimum length -1")]
    [InlineData("maximum length 2147483648")]
    [InlineData("exactly 999999999999999999999 digits")]
    [InlineData("Required unsupported")]
    [InlineData("Required Optional")]
    [InlineData("minimum length 5 maximum length 4")]
    [InlineData("exactly 4 digits minimum length 5")]
    public void Malformed_or_unsupported_rules_throw_a_validation_exception(string? validationRule)
    {
        var field = CreateField("Account number", "Text", validationRule!);

        var exception = Assert.Throws<BillerCatalogException>(() =>
            _validator.Validate(
                [field],
                new Dictionary<string, string> { ["Account number"] = "1234" }));

        Assert.Equal(BillerCatalogErrorKind.Validation, exception.Kind);
        Assert.Equal(
            "ValidationRule contains an unsupported or malformed rule.",
            exception.Message);
    }

    [Theory]
    [InlineData("minimum length 0", "1234", null)]
    [InlineData("maximum length 2147483647", "1234", null)]
    [InlineData("exactly 0 digits", "1", "Account number must contain exactly 0 digits.")]
    [InlineData("exactly 2147483647 digits", "1234", "Account number must contain exactly 2147483647 digits.")]
    public void Supported_numeric_rule_boundaries_are_parsed(
        string validationRule,
        string value,
        string? expectedError)
    {
        var field = CreateField("Account number", "Text", validationRule);

        var errors = _validator.Validate(
            [field],
            new Dictionary<string, string> { ["Account number"] = value });

        if (expectedError is null)
        {
            Assert.Empty(errors);
        }
        else
        {
            Assert.Equal([expectedError], errors);
        }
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
