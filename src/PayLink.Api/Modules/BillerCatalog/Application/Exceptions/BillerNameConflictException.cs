namespace PayLink.Api.Modules.BillerCatalog.Application.Exceptions;

public sealed class BillerNameConflictException : Exception
{
    private const string DefaultMessage = "A biller name conflicts with an existing name.";

    public BillerNameConflictException()
        : base(DefaultMessage)
    {
    }

    public BillerNameConflictException(Exception innerException)
        : base(DefaultMessage, innerException)
    {
    }
}
