
namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;

public class UpdateBillerRequest
{
    public string? Code { get; set; }
    public string? Name { get; set; }
    public string? ServiceType { get; set; }
    public string? Protocol { get; set; }
    public string? Status { get; set; }
    public string? AdapterKey { get; set; }
}
