using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Contributes items to the home queue (<c>GET /queue</c>, spec docs/specs/slice-4/email.md E34): proposals and
/// exceptions waiting for a person in one company. Modules register sources as services
/// (<c>IHostedModule.AddServices</c>); the endpoint asks every registered source for the caller's company and lists
/// their items newest first. Reads only; never writes.
/// </summary>
public interface IQueueSource
{
    /// <summary>The source's items for the scope's company.</summary>
    /// <param name="scope">The caller's tenant and company and the stores to read.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, CancellationToken cancellationToken = default);
}
