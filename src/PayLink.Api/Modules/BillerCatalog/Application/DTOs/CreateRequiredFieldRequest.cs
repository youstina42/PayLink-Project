
namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;

public class CreateRequiredFieldRequest
{
    public string Label { get; set; } = string.Empty;

    public string Type { get; set; } = string.Empty;

    public string ValidationRule { get; set; } = string.Empty;
}
