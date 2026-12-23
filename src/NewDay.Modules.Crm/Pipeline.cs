using NewDay.Kernel;

namespace NewDay.Modules.Crm;

/// <summary>One stage of the opportunity pipeline.</summary>
/// <param name="Code">The stage code: 1–20 characters, uppercase letters, digits, '-' or '_'; unique in the pipeline.</param>
/// <param name="Name">The stage name shown on lists and the board; required.</param>
/// <param name="Probability">The chance of winning at this stage, in percent, 0–100.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PipelineStage(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimetus")] string Name,
    [Label("en", "Probability (%)"), Label("et", "Tõenäosus (%)")] int Probability);

/// <summary>
/// Sets the company's opportunity pipeline: its stages, in order (spec R10–R12). A settings record
/// (<see cref="CrmStreams.Pipeline"/>), versioned; defining the same stages again saves nothing. Until a
/// company defines one, <see cref="CrmDefaults.Pipeline"/> applies.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Stages">The stages, in order; at least one.</param>
[ContractName("crm.define-pipeline")]
[Label("en", "Define sales pipeline")]
[Label("et", "Määra müügietapid")]
public sealed record DefinePipeline(
    Guid CommandId,
    [Label("en", "Stages"), Label("et", "Etapid")] IReadOnlyList<PipelineStage> Stages) : Command(CommandId);

/// <summary>The company's pipeline: a versioned settings record. Has no version field, so the kernel's <c>record.restore-version</c> sets it back.</summary>
/// <param name="Stages">The stages, in order.</param>
[Label("en", "Sales pipeline"), Label("et", "Müügietapid")]
public sealed record PipelineState(IReadOnlyList<PipelineStage> Stages);

/// <summary>Defaults of the CRM module until a company sets its own.</summary>
public static class CrmDefaults
{
    /// <summary>
    /// The pipeline of a company that has not defined one: QUALIFY "Qualification" 10 %, ANALYSIS "Needs
    /// analysis" 25 %, PROPOSAL "Proposal" 50 %, NEGOTIATION "Negotiation" 75 %. English names: English is
    /// the base language, and the stages are the company's data once it defines its own.
    /// </summary>
    public static PipelineState Pipeline { get; } = new(
    [
        new PipelineStage("QUALIFY", "Qualification", 10),
        new PipelineStage("ANALYSIS", "Needs analysis", 25),
        new PipelineStage("PROPOSAL", "Proposal", 50),
        new PipelineStage("NEGOTIATION", "Negotiation", 75),
    ]);
}
