
namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;

public class UpdateBillerServiceRequest
{
    public string Name { get; set; } = string.Empty;

    public decimal MinAmount { get; set; }

    public decimal MaxAmount { get; set; }
}
