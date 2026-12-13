namespace PayLink.Api.Modules.BillerCatalog.Application.DTOs;

public class CustomerInputValidationResultDto
{
    public bool IsValid { get; set; }
    public IReadOnlyList<string> Errors { get; set; } = Array.Empty<string>();
    public string? Message { get; set; }
}
