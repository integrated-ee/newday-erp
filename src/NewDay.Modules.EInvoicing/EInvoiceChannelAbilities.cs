using NewDay.Host.Identity;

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

    /// <summary>Whether <paramref name="environment"/> is one of the three, exactly. A server does not start with a channel that says anything else.</summary>
    /// <param name="environment">The name a channel gives.</param>
    public static bool IsKnown(string? environment) => environment is Local or Test or Live;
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
        : this("The channel could not be reached a moment ago, so it was not called.")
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
        : this("The channel's receiver list was never read.")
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

    /// <summary>
    /// Throws when a channel of this environment may not be used on this server: a live one without the setting, and any live
    /// one on a Development or Testing host. A name that is neither <see cref="EInvoiceEnvironments.Local"/> nor
    /// <see cref="EInvoiceEnvironments.Test"/> is treated as live, so a misspelt name never gets past the guard.
    /// </summary>
    /// <param name="channelEnvironment">The channel's environment (<see cref="EInvoiceEnvironments"/>).</param>
    /// <param name="allowLive">The value of <see cref="AllowLiveKey"/>.</param>
    /// <param name="hostEnvironment">The host environment's name.</param>
    /// <exception cref="InvalidOperationException">The channel may not be used here; the message names <see cref="AllowLiveKey"/>.</exception>
    public static void Check(string channelEnvironment, bool allowLive, string hostEnvironment)
    {
        ArgumentNullException.ThrowIfNull(channelEnvironment);
        ArgumentNullException.ThrowIfNull(hostEnvironment);
        if (channelEnvironment is EInvoiceEnvironments.Local or EInvoiceEnvironments.Test)
        {
            return;
        }

        if (OneTenantPerDatabase.IsDevelopmentLike(hostEnvironment))
        {
            throw new InvalidOperationException(
                $"An e-invoice channel in the environment '{channelEnvironment}' is never used when the host environment is {hostEnvironment}, whatever {AllowLiveKey} says: it would send real invoices. Use the channel's test environment.");
        }

        if (!allowLive)
        {
            throw new InvalidOperationException(
                $"An e-invoice channel in the environment '{channelEnvironment}' sends real invoices, so the server uses it only when the setting {AllowLiveKey} is true. Set it on the live server only.");
        }
    }
}
