// stub for tests (#84): the exceptions and records are complete, no behaviour is.
namespace NewDay.Modules.EInvoicing;

/// <summary>The environments a channel can talk to (spec docs/specs/e-invoice-channel-seams.md, decision 2).</summary>
public static class EInvoiceEnvironments
{
    /// <summary>A stand-in on the same machine; delivers nothing.</summary>
    public const string Local = "local";

    /// <summary>An operator's test service.</summary>
    public const string Test = "test";

    /// <summary>An operator's live service.</summary>
    public const string Live = "live";
}

/// <summary>What a channel needs to give a document its id in the file.</summary>
/// <param name="Account">The sender.</param>
/// <param name="Kind">Invoice or credit note.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The attempt, from 1.</param>
public sealed record EInvoiceDocumentIdRequest(EInvoiceChannelAccount Account, EInvoiceKind Kind, string DocumentType, string DocumentNo, int Attempt);

/// <summary>A channel with a list of everyone it reaches (spec e-invoice-channel-seams, decisions 6 to 9).</summary>
public interface IEInvoiceReceiverRegister
{
    /// <summary>The registration numbers of every receiver.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<string>> ListReceiversAsync(CancellationToken cancellationToken = default);

    /// <summary>The number the list would hold for this buyer, whose address has the country; null when the register cannot reach the buyer. Pure.</summary>
    /// <param name="buyer">The buyer.</param>
    string? NumberOf(EInvoiceParty buyer);
}

/// <summary>The channel answered and said no.</summary>
public sealed class EInvoiceChannelRefusedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EInvoiceChannelRefusedException()
        : this(new EInvoiceProblem(EInvoiceErrors.ChannelRejected, "The channel refused the request."))
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public EInvoiceChannelRefusedException(string message)
        : this(new EInvoiceProblem(EInvoiceErrors.ChannelRejected, message))
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public EInvoiceChannelRefusedException(string message, Exception innerException)
        : base(message, innerException) => Problem = new EInvoiceProblem(EInvoiceErrors.ChannelRejected, message);

    /// <summary>Creates the exception with the channel's answer.</summary>
    /// <param name="problem">The answer.</param>
    public EInvoiceChannelRefusedException(EInvoiceProblem problem)
        : base(problem?.Message) => Problem = problem ?? throw new ArgumentNullException(nameof(problem));

    /// <summary>What the channel answered.</summary>
    public EInvoiceProblem Problem { get; }
}

/// <summary>Thrown instead of a call during the one-minute pause; nothing was called.</summary>
public sealed class EInvoiceCallPausedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EInvoiceCallPausedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public EInvoiceCallPausedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public EInvoiceCallPausedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The register copy was never filled, so an automatic send cannot be decided. Its message has the last sync error.</summary>
public sealed class EInvoiceReceiversUnknownException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EInvoiceReceiversUnknownException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public EInvoiceReceiversUnknownException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public EInvoiceReceiversUnknownException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Keeps a server that is not meant to be live away from a live service (spec e-invoice-channel-seams, decision 3).</summary>
public static class EInvoiceLiveGuard
{
    /// <summary>The server setting that allows a live channel.</summary>
    public const string AllowLiveKey = "EInvoicing:AllowLive";

    /// <summary>Throws when a channel of this environment may not be used on this server.</summary>
    /// <param name="channelEnvironment">The channel's environment (<see cref="EInvoiceEnvironments"/>).</param>
    /// <param name="allowLive">The value of <see cref="AllowLiveKey"/>.</param>
    /// <param name="hostEnvironment">The host environment's name.</param>
    public static void Check(string channelEnvironment, bool allowLive, string hostEnvironment) => throw new NotImplementedException(); // stub for tests (#84)
}
