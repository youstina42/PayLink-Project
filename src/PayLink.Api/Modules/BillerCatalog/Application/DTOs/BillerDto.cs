namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;

public class BillerDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ServiceType { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string AdapterKey { get; set; } = string.Empty;
}
