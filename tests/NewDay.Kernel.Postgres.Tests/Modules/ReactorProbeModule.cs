using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>One call of an async reactor, as the probe saw it.</summary>
/// <param name="Reactor">Which reactor ran.</param>
/// <param name="Event">The event it got.</param>
/// <param name="Recorded">The recorded event it got.</param>
public sealed record ReactorCall(string Reactor, AccountOpened Event, RecordedEvent Recorded);

/// <summary>Records async reactor calls.</summary>
public sealed class ReactorProbe
{
    private readonly ConcurrentQueue<ReactorCall> _calls = new();

    /// <summary>Every call so far, in order.</summary>
    public IReadOnlyList<ReactorCall> Calls => _calls.ToArray();

    /// <summary>Records a call.</summary>
    /// <param name="call">The call.</param>
    public void Add(ReactorCall call) => _calls.Enqueue(call);
}

/// <summary>
/// Two async reactors on <see cref="AccountOpened"/>, registered in order "first", "second". The first
/// gives every new account a welcome deposit through the kernel, with a command id derived from the
/// account, so a redelivered event is recognised as a duplicate.
/// </summary>
/// <param name="probe">Where calls are recorded.</param>
public sealed class ReactorProbeModule(ReactorProbe probe) : IModule
{
    public const decimal Welcome = 7m;

    public string Name => "reactor-probe";

    public static Guid WelcomeId(string accountNo) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("reactor-probe/" + accountNo)).AsSpan(0, 16));

    public void Register(IModuleBuilder builder) => builder
        .React(new First(probe))
        .React(new Second(probe));

    private sealed class First(ReactorProbe probe) : IAsyncReactor<AccountOpened>
    {
        public async Task ReactAsync(AccountOpened @event, RecordedEvent recorded, IKernel kernel, CancellationToken cancellationToken)
        {
            probe.Add(new ReactorCall("first", @event, recorded));
            await kernel.ExecuteAsync(
                TestContexts.Default,
                CommandPlan.Of(new Deposit(WelcomeId(@event.AccountNo), @event.AccountNo, Welcome)),
                cancellationToken);
        }
    }

    private sealed class Second(ReactorProbe probe) : IAsyncReactor<AccountOpened>
    {
        public Task ReactAsync(AccountOpened @event, RecordedEvent recorded, IKernel kernel, CancellationToken cancellationToken)
        {
            probe.Add(new ReactorCall("second", @event, recorded));
            return Task.CompletedTask;
        }
    }
}
