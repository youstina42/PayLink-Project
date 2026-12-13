namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;

public class RequiredFieldDto
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string ValidationRule { get; set; } = string.Empty;
}
