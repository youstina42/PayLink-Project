
using System.Globalization;
using System.Text.RegularExpressions;
using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.Application.Exceptions;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;

namespace PayLink.Api.Modules.BillerCatalog.Application.Validators;

public class CustomerInputValidator : ICustomerInputValidator
{
    private const string InvalidValidationRuleMessage =
        "ValidationRule contains an unsupported or malformed rule.";

    private static readonly Regex ValidationRuleClausePattern = new(
        @"\G\s*(?:(?<required>Required)|(?<optional>Optional)|(?<digits>Digits\s+only)|(?<letters>Letters\s+only)|exactly\s+(?<exact>[0-9]+)\s+digits|min(?:imum)?\s+length\s+(?<minimum>[0-9]+)|max(?:imum)?\s+length\s+(?<maximum>[0-9]+))(?=\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public void ValidateRule(string validationRule)
    {
        _ = ParseValidationRule(validationRule);
    }

    public List<string> Validate(
        List<RequiredField> fields,
        Dictionary<string, string> customerInputs)
    {
        var errors = new List<string>();

        foreach (var field in fields)
        {
            var rule = ParseValidationRule(field.ValidationRule);
            var value = customerInputs
                     .FirstOrDefault(input =>
                         string.Equals(
                             input.Key,
                             field.Label,
                             StringComparison.OrdinalIgnoreCase))
                     .Value;

            if (string.IsNullOrWhiteSpace(value))
            {
                if (rule.IsRequired)
                {
                    errors.Add($"{field.Label} is required.");
                }

                continue;
            }

            if (field.Type.Equals("Number", StringComparison.OrdinalIgnoreCase) ||
                rule.DigitsOnly)
            {
                if (!value.All(char.IsDigit))
                {
                    errors.Add($"{field.Label} must contain digits only.");
                    continue;
                }
            }

            if (rule.LettersOnly)
            {
                if (!value.All(c => char.IsLetter(c) || char.IsWhiteSpace(c)))
                {
                    errors.Add($"{field.Label} must contain letters only.");
                    continue;
                }
            }

            if (rule.ExactDigits is int requiredLength)
            {
                if (!value.All(char.IsDigit) ||
                    value.Length != requiredLength)
                {
                    errors.Add(
                        $"{field.Label} must contain exactly {requiredLength} digits.");
                    continue;
                }
            }

            if (rule.MinimumLength is int minLength)
            {
                if (value.Length < minLength)
                {
                    errors.Add(
                        $"{field.Label} must contain at least {minLength} characters.");
                }
            }

            if (rule.MaximumLength is int maxLength)
            {
                if (value.Length > maxLength)
                {
                    errors.Add(
                        $"{field.Label} must contain at most {maxLength} characters.");
                }
            }
        }

        return errors;
    }

    private static ParsedValidationRule ParseValidationRule(string? validationRule)
    {
        if (validationRule is null)
        {
            throw InvalidValidationRule();
        }

        var normalizedRule = validationRule.Trim();
        var parsedRule = new ParsedValidationRule();
        var position = 0;

        while (position < normalizedRule.Length)
        {
            var match = ValidationRuleClausePattern.Match(normalizedRule, position);
            if (!match.Success)
            {
                throw InvalidValidationRule();
            }

            if (match.Groups["required"].Success)
            {
                if (parsedRule.IsOptional)
                {
                    throw InvalidValidationRule();
                }

                parsedRule.IsRequired = true;
            }
            else if (match.Groups["optional"].Success)
            {
                if (parsedRule.IsRequired)
                {
                    throw InvalidValidationRule();
                }

                parsedRule.IsOptional = true;
            }
            else if (match.Groups["digits"].Success)
            {
                parsedRule.DigitsOnly = true;
            }
            else if (match.Groups["letters"].Success)
            {
                parsedRule.LettersOnly = true;
            }
            else if (match.Groups["exact"].Success)
            {
                if (parsedRule.ExactDigits.HasValue ||
                    !TryParseLength(match.Groups["exact"].Value, out var parsedExactDigits))
                {
                    throw InvalidValidationRule();
                }

                parsedRule.ExactDigits = parsedExactDigits;
            }
            else if (match.Groups["minimum"].Success)
            {
                if (parsedRule.MinimumLength.HasValue ||
                    !TryParseLength(match.Groups["minimum"].Value, out var parsedMinimumLength))
                {
                    throw InvalidValidationRule();
                }

                parsedRule.MinimumLength = parsedMinimumLength;
            }
            else if (match.Groups["maximum"].Success)
            {
                if (parsedRule.MaximumLength.HasValue ||
                    !TryParseLength(match.Groups["maximum"].Value, out var parsedMaximumLength))
                {
                    throw InvalidValidationRule();
                }

                parsedRule.MaximumLength = parsedMaximumLength;
            }

            position = match.Index + match.Length;
        }

        if (parsedRule.MinimumLength > parsedRule.MaximumLength ||
            parsedRule.ExactDigits is int exactDigits &&
            (parsedRule.MinimumLength is int minimumLength && exactDigits < minimumLength ||
             parsedRule.MaximumLength is int maximumLength && exactDigits > maximumLength))
        {
            throw InvalidValidationRule();
        }

        return parsedRule;
    }

    private static bool TryParseLength(string value, out int length) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out length);

    private static BillerCatalogException InvalidValidationRule() =>
        new(BillerCatalogErrorKind.Validation, InvalidValidationRuleMessage);

    private sealed class ParsedValidationRule
    {
        public bool IsRequired { get; set; }
        public bool IsOptional { get; set; }
        public bool DigitsOnly { get; set; }
        public bool LettersOnly { get; set; }
        public int? ExactDigits { get; set; }
        public int? MinimumLength { get; set; }
        public int? MaximumLength { get; set; }
    }
}
