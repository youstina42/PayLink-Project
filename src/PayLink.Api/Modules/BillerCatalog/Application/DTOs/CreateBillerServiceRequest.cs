namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;
//Instead of allowing the user to send every property of BillerService, we only accept the information needed to create it.
public class CreateBillerServiceRequest
{
    public string Name { get; set; } = string.Empty;

    public decimal MinAmount { get; set; }

    public decimal MaxAmount { get; set; }
}
