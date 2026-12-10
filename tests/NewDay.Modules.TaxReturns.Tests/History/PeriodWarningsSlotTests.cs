using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// docs/specs/vat-returns-history.md, "EE pack v20", decision E2 and scenario KD10 (core, country-neutral): the slot
/// <c>tax-returns.period-warnings</c> is asked by the period's preview with the company, its country, the period's
/// definition version, the preview's next step and the reader's today, and its answer is appended after every warning the
/// preview already has. No command, simulation or close asks it.
/// </summary>
public sealed class PeriodWarningsSlotTests
{
    private const string ProbeCode = "probe.period-warning";

    private static readonly DateOnly Today = new(2027, 1, 21);

    /// <summary>November filed, then a sale dated 28 Nov posted 10 Dec (K20): TEST November needs an amendment.</summary>
    private static (InMemoryKernel Kernel, ProbeWarningsModule Probe) NovemberLate()
    {
        var probe = new ProbeWarningsModule();
        var kernel = NewKernel(TaxReturnTestData.Modules(new TestReturnModule(), probe), NovemberDocuments());
        Run(kernel, File(Test, November));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        return (kernel, probe);
    }

    [Fact]
    public void KD10_the_preview_asks_the_slot_with_the_period_and_today_and_appends_its_answer_last()
    {
        // [SCENARIO] KD10.
        var (kernel, probe) = NovemberLate();
        probe.Enabled = false;
        var without = Detail(kernel, Test, November, Today);
        probe.Enabled = true;
        probe.Requests.Clear();

        var with = Detail(kernel, Test, November, Today);

        Assert.Equal(TaxReturnNextStep.Amend, with.Preview.Next);
        var request = Assert.Single(probe.Requests, r => r.Definition.Code == Test);
        Assert.Equal(
            (Company, "EE", Test, November, TaxReturnNextStep.Amend, Today),
            (request.Company, request.Country, request.Definition.Code, request.PeriodStart, request.Next, request.Today));
        Assert.Equal(ProbeCode, with.Preview.Warnings[^1].Code);
        Assert.Equal(Json(without.Preview.Warnings), Json(with.Preview.Warnings.Take(with.Preview.Warnings.Count - 1)));
        Assert.Equal(without.Preview.File!.Hash, with.Preview.File!.Hash);
        Assert.DoesNotContain(without.Preview.Warnings, w => w.Code == ProbeCode);
    }

    [Fact]
    public void KD10_the_request_carries_the_readers_today_and_the_next_step_of_a_period_to_file()
    {
        var (kernel, probe) = NovemberLate();
        probe.Requests.Clear();

        var december = Detail(kernel, Test, December, new DateOnly(2027, 2, 3));

        var request = Assert.Single(probe.Requests, r => r.Definition.Code == Test);
        Assert.Equal((December, december.Preview.Next, new DateOnly(2027, 2, 3)), (request.PeriodStart, request.Next, request.Today));
        Assert.Equal(TaxReturnNextStep.File, request.Next);
    }

    [Fact]
    public void KD10_no_command_or_simulation_asks_the_slot_and_the_amendment_carries_no_slot_warning()
    {
        var (kernel, probe) = NovemberLate();
        probe.Requests.Clear();

        var simulated = Simulate(kernel, Amend(Test, November));
        var executed = Run(kernel, Amend(Test, November));

        Assert.Empty(probe.Requests);
        Assert.DoesNotContain(simulated.Steps.SelectMany(s => s.Warnings), w => w.Code == ProbeCode);
        Assert.DoesNotContain(executed.Steps.SelectMany(s => s.Warnings), w => w.Code == ProbeCode);
        Assert.Single(executed.Events.Select(e => e.Event).OfType<TaxReturnAmended>());
    }

    [Fact]
    public void KD10_neither_period_close_nor_filing_another_period_asks_the_slot()
    {
        // E2: no close and no filing asks the slot (review of #555). December is filed (a nil return), November's
        // accounting period is closed; each simulated first (Close and Simulate assert simulate equals commit).
        var (kernel, probe) = NovemberLate();
        probe.Requests.Clear();

        var simulatedFile = Simulate(kernel, File(Test, December));
        var filed = Run(kernel, File(Test, December));
        var closeWarnings = Close(kernel, November);

        Assert.Empty(probe.Requests);
        Assert.Single(filed.Events.Select(e => e.Event).OfType<TaxReturnFiled>());
        Assert.DoesNotContain(simulatedFile.Steps.SelectMany(s => s.Warnings), w => w.Code == ProbeCode);
        Assert.DoesNotContain(filed.Steps.SelectMany(s => s.Warnings), w => w.Code == ProbeCode);
        Assert.DoesNotContain(closeWarnings, w => w.Code == ProbeCode);
    }

    /// <summary>A test provider of the period-warnings slot: records each request and answers one warning echoing it.</summary>
    private sealed class ProbeWarningsModule : IModule
    {
        public bool Enabled { get; set; } = true;

        public List<TaxPeriodWarningRequest> Requests { get; } = [];

        public string Name => "probe-period-warnings";

        public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.PeriodWarnings, new Provider(this));

        private sealed class Provider(ProbeWarningsModule owner) : IChainedProvider<TaxPeriodWarningRequest, IReadOnlyList<TypedError>>
        {
            public IReadOnlyList<TypedError> Provide(TaxPeriodWarningRequest request, IReadOnlyList<TypedError> previous, IReadContext reads)
            {
                if (!owner.Enabled)
                {
                    return previous;
                }

                lock (owner.Requests)
                {
                    owner.Requests.Add(request);
                }

                return
                [
                    .. previous,
                    new TypedError(ProbeCode, "Probe.", args: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["returnCode"] = request.Definition.Code,
                        ["periodStart"] = ErrorArgs.Date(request.PeriodStart),
                        ["today"] = request.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    }),
                ];
            }
        }
    }
}
