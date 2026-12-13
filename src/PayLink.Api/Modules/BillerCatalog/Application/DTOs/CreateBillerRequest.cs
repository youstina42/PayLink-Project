
namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;

public class CreateBillerRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ServiceType { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    public string AdapterKey { get; set; } = string.Empty;
    public List<CreateBillerServiceRequest> Services { get; set; } = [];
}
