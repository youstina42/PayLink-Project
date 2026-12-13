namespace PayLink.Api.Modules.BillerCatalog.Application.Exceptions;

public enum BillerCatalogErrorKind
{
    NotFound,
    Validation,
    Conflict
}

public sealed class BillerCatalogException : Exception
{
    public BillerCatalogErrorKind Kind { get; }

    public BillerCatalogException(BillerCatalogErrorKind kind, string message)
        : base(message)
    {
        Kind = kind;
    }
}
