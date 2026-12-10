using NewDay.Kernel;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R10–R12: opportunity stages are data. A company uses <see cref="CrmDefaults.Pipeline"/> until it
/// defines its own with <c>crm.define-pipeline</c>, a versioned settings record. Won and lost are outcomes,
/// not stages.
/// </summary>
public sealed class PipelineTests
{
    private static readonly StreamId Pipeline = CrmStreams.Pipeline(Company);

    private static PipelineStage[] LeadAndProposal() => [new("LEAD", "Lead", 5), new("PROPOSAL", "Proposal", 50)];

    [Fact]
    public void R10_the_default_pipeline_has_four_stages_in_order()
    {
        // [SCENARIO] R10: QUALIFY 10, ANALYSIS 25, PROPOSAL 50, NEGOTIATION 75. Changing it changes every
        // company that has not defined its own pipeline, so the values are pinned here.
        JsonEqual(
            new PipelineState([new("QUALIFY", "Qualification", 10), new("ANALYSIS", "Needs analysis", 25), new("PROPOSAL", "Proposal", 50), new("NEGOTIATION", "Negotiation", 75)]),
            CrmDefaults.Pipeline);
    }

    [Fact]
    public void R10_without_a_pipeline_a_new_opportunity_starts_in_the_default_first_stage()
    {
        var result = WithContacts().When(NewOpportunity());

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal("QUALIFY", Assert.IsType<OpportunityCreated>(Assert.Single(result.Executed.Events).Event).Stage);
        Assert.Null(result.Kernel.State<PipelineState>(Pipeline)); // the default is not saved as a record
    }

    [Fact]
    public void R10_defining_a_pipeline_saves_version_1_of_the_setting()
    {
        var result = WithCustomer().When(new DefinePipeline(Id(), LeadAndProposal())).ThenState(Pipeline, new PipelineState(LeadAndProposal()));

        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal((Pipeline, 1L), (saved.Record, saved.Version));
        Assert.Empty(result.Executed.Events);
    }

    [Fact]
    public void R10_after_defining_a_pipeline_opportunities_use_its_stages()
    {
        var kernel = NewKernel(NewCompanyContact(), new DefinePipeline(Id(), LeadAndProposal()));

        Run(kernel, NewOpportunity());
        Refused(Try(kernel, NewOpportunity(Guid.NewGuid(), stage: "QUALIFY")), CrmErrors.OpportunityStageNotFound, "stage");

        Assert.Equal("LEAD", State<OpportunityState>(kernel, CrmStreams.Opportunity(Company, OpportunityO))!.Stage);
    }

    [Fact]
    public void R10_defining_the_same_stages_again_saves_nothing()
    {
        var result = WithCustomer().GivenExecuted(new DefinePipeline(Id(), LeadAndProposal())).When(new DefinePipeline(Id(), LeadAndProposal()));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Empty(result.Executed.Records);
        Assert.Single(Versions(result.Kernel, Pipeline));
    }

    [Fact]
    public void R10_redefining_saves_a_new_version_and_the_generic_restore_sets_it_back()
    {
        // PipelineState has no version field, so the kernel's record.restore-version is the set-back (ADR 0006 item 5).
        var other = new PipelineStage[] { new("NEW", "New", 10), new("WON-SOON", "Nearly there", 90) };
        var kernel = NewKernel(new DefinePipeline(Id(), LeadAndProposal()), new DefinePipeline(Id(), other));
        JsonEqual(new PipelineState(other), State<PipelineState>(kernel, Pipeline));

        Run(kernel, new RestoreRecordVersion(Id(), Pipeline.ToString(), 1));

        JsonEqual(new PipelineState(LeadAndProposal()), State<PipelineState>(kernel, Pipeline));
        Assert.Equal(3, Versions(kernel, Pipeline).Length);
    }

    [Fact]
    public void R11_a_pipeline_without_stages_is_refused() =>
        WithCustomer().When(new DefinePipeline(Id(), [])).ThenRefused(CrmErrors.PipelineNoStages, "stages");

    [Fact]
    public void R11_two_stages_with_one_code_are_refused_on_the_second() =>
        WithCustomer()
            .When(new DefinePipeline(Id(), [new("PROPOSAL", "Proposal", 50), new("PROPOSAL", "Second proposal", 60)]))
            .ThenRefused(CrmErrors.PipelineDuplicateStage, "stages[1].code");

    [Theory]
    [InlineData("a b")]
    [InlineData("")]
    [InlineData("lead")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")]
    [InlineData("LEAD/1")]
    public void R11_a_stage_code_that_is_not_1_to_20_uppercase_letters_digits_dashes_or_underscores_is_refused(string code) =>
        WithCustomer()
            .When(new DefinePipeline(Id(), [new(code, "Lead", 5)]))
            .ThenRefused(CrmErrors.PipelineStageCodeInvalid, "stages[0].code");

    [Theory]
    [InlineData("LEAD")]
    [InlineData("WON_SOON")]
    [InlineData("STAGE-2")]
    [InlineData("ABCDEFGHIJKLMNOPQRST")]
    public void R11_valid_stage_codes_are_accepted(string code) =>
        WithCustomer()
            .When(new DefinePipeline(Id(), [new(code, "Lead", 5)]))
            .ThenState(Pipeline, new PipelineState([new(code, "Lead", 5)]));

    [Fact]
    public void R11_a_stage_without_a_name_is_refused() =>
        WithCustomer().When(new DefinePipeline(Id(), [new("LEAD", " ", 5)])).ThenRefused(CrmErrors.PipelineStageNameRequired, "stages[0].name");

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void R11_a_probability_outside_0_to_100_is_refused(int probability) =>
        WithCustomer().When(new DefinePipeline(Id(), [new("LEAD", "Lead", probability)])).ThenRefused(CrmErrors.PipelineProbabilityInvalid, "stages[0].probability");

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void R11_probabilities_0_and_100_are_accepted(int probability) =>
        WithCustomer()
            .When(new DefinePipeline(Id(), [new("LEAD", "Lead", probability)]))
            .ThenState(Pipeline, new PipelineState([new("LEAD", "Lead", probability)]));

    [Fact]
    public void R12_removing_a_stage_an_opportunity_is_in_keeps_the_opportunity_in_it_until_moved()
    {
        // [SCENARIO] R12, open question 4: allowed; the opportunity keeps ANALYSIS, but ANALYSIS can no longer be chosen.
        var kernel = NewKernel(NewCompanyContact(), NewOpportunity(stage: "ANALYSIS"));
        var o = CrmStreams.Opportunity(Company, OpportunityO);

        Run(kernel, new DefinePipeline(Id(), LeadAndProposal()));

        Assert.Equal("ANALYSIS", State<OpportunityState>(kernel, o)!.Stage);
        Refused(Try(kernel, new MoveOpportunity(Id(), OpportunityO, "ANALYSIS")), CrmErrors.OpportunityStageNotFound, "stage");
        Run(kernel, new MoveOpportunity(Id(), OpportunityO, "PROPOSAL"));
        Assert.Equal("PROPOSAL", State<OpportunityState>(kernel, o)!.Stage);
    }
}
