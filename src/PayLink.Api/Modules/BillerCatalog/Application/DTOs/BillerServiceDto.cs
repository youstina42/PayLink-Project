namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;

public class BillerServiceDto
{
    public Guid Id { get; set; }
    public Guid BillerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal MinAmount { get; set; }
    public decimal MaxAmount { get; set; }
    public string Status { get; set; } = string.Empty;
}
