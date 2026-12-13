namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;
//CustomerInputs stores the field labels and values entered by the customer.
public class ValidateCustomerInputRequest
{
    public Dictionary<string, string> CustomerInputs { get; set; } = new();
}
