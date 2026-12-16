using PayLink.Api.Data;

namespace PayLink.Api.Modules.BillerCatalog.Application.Interfaces;

public interface ICustomerInputValidator
{
    void ValidateRule(string validationRule);

    List<string> Validate(
        List<RequiredField> fields,
        Dictionary<string, string> customerInputs);
}
