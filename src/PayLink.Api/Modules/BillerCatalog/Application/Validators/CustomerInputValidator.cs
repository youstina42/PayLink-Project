
using PayLink.Api.Data;
using System.Text.RegularExpressions;

namespace PayLink.Api.Modules.BillerCatalog.Application.Validators;

public class CustomerInputValidator
{
    public List<string> Validate(
        List<RequiredField> fields,
        Dictionary<string, string> customerInputs)
    {
        var errors = new List<string>();

        foreach (var field in fields)
        {
            var value = customerInputs
                     .FirstOrDefault(input =>
                         string.Equals(
                             input.Key,
                             field.Label,
                             StringComparison.OrdinalIgnoreCase))
                     .Value;

            bool isRequired = Regex.IsMatch(
                field.ValidationRule,
                @"\bRequired\b",
                RegexOptions.IgnoreCase);

            // Check required fields
            if (string.IsNullOrWhiteSpace(value))
            {
                if (isRequired)
                {
                    errors.Add($"{field.Label} is required.");
                }

                continue;
            }

            // Check Number type
            if (field.Type.Equals(
                "Number",
                StringComparison.OrdinalIgnoreCase))
            {
                if (!value.All(char.IsDigit))
                {
                    errors.Add($"{field.Label} must contain digits only.");
                    continue;
                }
            }

            // Check Digits only rule
            if (Regex.IsMatch(field.ValidationRule,
                @"\bDigits only\b",
                RegexOptions.IgnoreCase))
            {
                if (!value.All(char.IsDigit))
                {
                    errors.Add($"{field.Label} must contain digits only.");
                    continue;
                }
            }

            // Check Letters only rule
            if (Regex.IsMatch(field.ValidationRule,
                @"\bLetters only\b",
                RegexOptions.IgnoreCase))
            {
                if (!value.All(c => char.IsLetter(c) || char.IsWhiteSpace(c)))
                {
                    errors.Add($"{field.Label} must contain letters only.");
                    continue;
                }
            }

            // Check exact digit length
            var exactMatch = Regex.Match(
                field.ValidationRule,
                @"exactly\s+(\d+)\s+digits",
                RegexOptions.IgnoreCase);

            if (exactMatch.Success)
            {
                int requiredLength = int.Parse(exactMatch.Groups[1].Value);

                if (!value.All(char.IsDigit) ||
                    value.Length != requiredLength)
                {
                    errors.Add(
                        $"{field.Label} must contain exactly {requiredLength} digits.");
                    continue;
                }
            }

            // Check minimum length
            var minMatch = Regex.Match(
                field.ValidationRule,
                @"min(?:imum)?\s+length\s+(\d+)",
                RegexOptions.IgnoreCase);

            if (minMatch.Success)
            {
                int minLength = int.Parse(minMatch.Groups[1].Value);

                if (value.Length < minLength)
                {
                    errors.Add(
                        $"{field.Label} must contain at least {minLength} characters.");
                }
            }

            // Check maximum length
            var maxMatch = Regex.Match(
                field.ValidationRule,
                @"max(?:imum)?\s+length\s+(\d+)",
                RegexOptions.IgnoreCase);

            if (maxMatch.Success)
            {
                int maxLength = int.Parse(maxMatch.Groups[1].Value);

                if (value.Length > maxLength)
                {
                    errors.Add(
                        $"{field.Label} must contain at most {maxLength} characters.");
                }
            }
        }

        return errors;
    }
}
