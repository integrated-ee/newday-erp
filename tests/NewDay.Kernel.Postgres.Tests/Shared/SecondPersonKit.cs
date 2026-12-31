using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Givens and helpers of docs/specs/second-person-setting.md (#1107), shared by its scenarios, properties and race tests.</summary>
public static class SecondPersonKit
{
    public static readonly StreamId TheRecord = SecondPerson.Record(Ctx.Company);

    /// <summary>A rule that makes people's memos wait: what makes a plan around an approval wait itself.</summary>
    public static readonly PolicyRule HoldMemos = Rule("memos", ActorKind.Person, "memo-test.write", AutonomyLevel.ApprovalRequired);

    public static IModule[] Modules() =>
        [new PayTestModule(), new MemoTestModule(), new ManualJournalTestModule(), new SecondPersonTestModule(), new CompanyArchiveModule()];

    public static DefineNumberSeries JournalSeries() => new(Id(), ManualJournalTestModule.Series, "MJ-", 0, 0);

    /// <summary>Bot asks, from an e-mail, to change a party's bank account: a consequence class holds it, with no policy record at all.</summary>
    public static ChangeBank BankChange(string party = "V") => new(Id(), party, FollowUpPolicyKit.TestIban);

    public static CommandContext BotFromEmail => Bot.From("email");

    public static WriteMemo Memo(string key = "m") => new(Id(), key, "memo " + key);

    public static ApproveApproval Approve(Guid approval) => new(Id(), approval);

    /// <summary>Ann saves the value; it must commit.</summary>
    public static async Task SetSecondPersonAsync(this IKernel kernel, bool required, CommandContext? who = null)
    {
        var result = await kernel.ExecuteAsync(who ?? Ann, CommandPlan.Of(new SetSecondPerson(Id(), required)), Ct);
        Assert.True(result.Committed && result.Succeeded, $"Given policy.set-second-person {required} must commit, but got {Canon.Json(result.Errors)}.");
    }

    /// <summary>The plan must be stored for approval; returns the approval's id.</summary>
    public static async Task<Guid> AskAsync(this IKernel kernel, CommandContext who, params Command[] commands)
    {
        var asked = await kernel.ExecuteAsync(who, new CommandPlan(Id(), commands), Ct);
        Assert.False(asked.Committed);
        return asked.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"Given: {who.Actor.Id}'s plan must wait for approval, got {Canon.Json(asked.Errors)}.");
    }

    public static void IsSelfApproval(TypedError error) => Assert.Equal((ApprovalErrorCodes.SelfApproval, "four-eyes"), (error.Code, error.Rule));

    public static void NeedsSignIn(TypedError error) => Assert.Equal((KernelErrorCodes.SignedInPersonRequired, "signed-in-person"), (error.Code, error.Rule));
}
