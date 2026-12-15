namespace PayLink.Api.Modules.BillerCatalog.Application.Exceptions;

public sealed class BillerCodeConflictException : Exception
{
    private const string DefaultMessage = "A biller code conflicts with an existing code.";

    public BillerCodeConflictException()
        : base(DefaultMessage)
    {
    }

    public BillerCodeConflictException(Exception innerException)
        : base(DefaultMessage, innerException)
    {
    }
}
