namespace NewDay.Kernel.Postgres;

/// <summary>
/// The kernel refused to start or to rebuild (#826): its database records synchronous projection categories or list indexes
/// that its catalog does not have and that <see cref="PostgresKernelOptions.ForgettableProjections"/> does not name. Going on
/// would have deleted their rows. Nothing was built, recorded or deleted.
/// </summary>
public sealed class UnknownProjectionsException : InvalidOperationException
{
    /// <summary>Creates the exception with a default message.</summary>
    public UnknownProjectionsException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public UnknownProjectionsException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public UnknownProjectionsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for the names the kernel found; the message lists them.</summary>
    /// <param name="names">The categories and list indexes the catalog does not have, in ordinal order.</param>
    public UnknownProjectionsException(IReadOnlyList<string> names)
        : base($"The database keeps projections or list indexes that these modules do not have, and going on would delete them: {string.Join(", ", names)}. Nothing was changed.") =>
        Names = names;

    /// <summary>The categories and list indexes the catalog does not have, in ordinal order.</summary>
    public IReadOnlyList<string> Names { get; } = [];
}
