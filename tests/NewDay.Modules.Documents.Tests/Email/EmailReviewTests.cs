using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using static NewDay.Modules.Documents.Tests.Emails.EmailTestData;

namespace NewDay.Modules.Documents.Tests.Emails;

/// <summary>
/// Spec docs/specs/slice-4/email.md §9 (E45–E56, the review findings): person-only sending, the daily limit, the
/// profile e-mail, deferrals given up by time, no resend after acceptance, stuck messages in the queue and the list's
/// filters.
/// </summary>
public sealed class EmailReviewTests
{
    private static readonly DateTimeOffset Day1 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private static readonly CompanyId OtherCompany = new(new Guid("0b000000-0000-4000-8000-0000000000b2"));

    private static InMemoryKernel RenderedKernel(TimeProvider? clock = null)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        DocumentsTestData.Given(kernel, [.. Setup(), V1Invoice(), Rendered()]);
        return kernel;
    }

    // --- E45: only a person sends ----------------------------------------------------------------------

    [Fact]
    public void E45_an_agent_is_refused_and_nothing_is_written_while_the_person_may_send()
    {
        var kernel = RenderedKernel();
        var log = kernel.Log.Count;
        var send = Send();

        var simulated = kernel.Simulate(TestContexts.AgentForUser, CommandPlan.Of(send));
        var executed = kernel.Execute(TestContexts.AgentForUser, CommandPlan.Of(send));

        Assert.Equal(EmailErrors.PersonOnly, Refusal(executed, EmailErrors.PersonOnly).Code);
        Assert.Contains(simulated.Errors, e => e.Code == EmailErrors.PersonOnly);
        Assert.Equal(log, kernel.Log.Count);
        Assert.True(Ok(kernel, Send()).Committed);
    }

    [Fact]
    public void E45_an_agent_without_a_person_behind_it_is_refused_too()
    {
        var kernel = RenderedKernel();
        var agent = TestContexts.Default with { Actor = new Actor("night-agent", ActorKind.Agent), OnBehalfOf = null };

        var result = kernel.Execute(agent, CommandPlan.Of(Send()));

        Refusal(result, EmailErrors.PersonOnly);
    }

    [Fact]
    public void E45_person_only_applies_to_sending_not_to_the_workers_record_commands()
    {
        // The worker records outcomes as a system actor: person-only applies to email.send, not to the record commands.
        var kernel = RenderedKernel();
        var send = Send();
        Ok(kernel, send);

        var system = TestContexts.Default with { Actor = DocumentEmailWorker.Actor };
        Assert.True(Ok(kernel, new RecordEmailSent(Id(), send.CommandId, "fake", "fake-1"), system).Committed);
    }

    // --- E47: the worker sends at most 200 a day per company ---------------------------------------------

    private static async Task<(EmailRig Rig, TestClock Clock, DocumentEmailWorker Worker)> LimitRigAsync()
    {
        var clock = new TestClock(Day1);
        var rig = await RigAsync(clock);
        var worker = new DocumentEmailWorker(rig.Kernel, rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant) { Clock = clock };
        return (rig, clock, worker);
    }

    [Fact]
    public async Task E47_the_201st_message_of_a_day_is_held_not_refused_and_sent_the_next_day()
    {
        var (rig, clock, worker) = await LimitRigAsync();
        Assert.Equal(200, EmailLimits.SendsPerCompanyPerDay);
        var sends = Enumerable.Range(0, EmailLimits.SendsPerCompanyPerDay + 1).Select(i => Send(to: $"r{i}@acme.ee")).ToArray();
        var triggers = sends.Select(rig.Request).ToArray(); // email.send is never refused for the limit

        var outcomes = new List<EmailOutcome>();
        foreach (var trigger in triggers)
        {
            clock.Now = clock.Now.AddMinutes(2); // all on 20 Nov (UTC)
            outcomes.Add(await worker.HandleAsync(trigger, Ct));
        }

        Assert.All(outcomes.Take(200), o => Assert.Equal(EmailOutcomeKind.Sent, o.Kind));
        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Held, sends[200].CommandId), outcomes[200]);
        Assert.Equal(200, rig.Transport.Calls.Count);
        Assert.Equal(EmailStatus.Requested, Message(rig.Kernel, sends[200].CommandId)!.Status);
        Assert.Equal([triggers[200].Event], rig.MessageEvents(sends[200].CommandId));

        clock.Now = new DateTimeOffset(2026, 11, 20, 23, 59, 59, TimeSpan.Zero);
        Assert.Equal(EmailOutcomeKind.Held, (await worker.HandleAsync(triggers[200], Ct)).Kind);

        clock.Now = new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero);
        var nextDay = await worker.HandleAsync(triggers[200], Ct);

        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Sent, sends[200].CommandId), nextDay);
        Assert.Equal(201, rig.Transport.Calls.Count);
        Assert.Equal("r200@acme.ee", rig.Transport.Calls[^1].To.Single().Address);
    }

    [Fact]
    public async Task E47_the_count_survives_a_new_worker_and_another_companys_sends_do_not_count()
    {
        var (rig, clock, worker) = await LimitRigAsync();
        var other = TestContexts.Default with { Company = OtherCompany };
        var from = rig.Kernel.Log.Count;
        foreach (var command in new Command[]
        {
            new CreateCompany(Id(), OtherCompany.Value, "Beta OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(), NewCustomer(), Profile(), V1Invoice(),
        })
        {
            Ok(rig.Kernel, command, other);
        }

        await rig.Render.DeliverFromAsync(from); // Beta's SI-1 gets its PDF
        foreach (var i in Enumerable.Range(0, EmailLimits.SendsPerCompanyPerDay))
        {
            Ok(rig.Kernel, Send(to: $"b{i}@acme.ee"), other);
            var trigger = rig.Kernel.Log[^1];
            Assert.Equal(EmailOutcomeKind.Sent, (await worker.HandleAsync(trigger, Ct)).Kind);
        }

        // Demo's first message of the day is sent although Beta reached its limit.
        Assert.Equal(EmailOutcomeKind.Sent, (await worker.HandleAsync(rig.Request(Send()), Ct)).Kind);

        // Beta's 201st is held, also by a worker started afresh (the count is not kept in memory only).
        Ok(rig.Kernel, Send(to: "b-over@acme.ee"), other);
        var over = rig.Kernel.Log[^1];
        var restarted = new DocumentEmailWorker(rig.Kernel, rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant) { Clock = clock };
        Assert.Equal(EmailOutcomeKind.Held, (await restarted.HandleAsync(over, Ct)).Kind);
    }

    [Fact]
    public async Task E47_a_held_message_is_a_queue_item_until_it_is_sent()
    {
        var (rig, clock, worker) = await LimitRigAsync();
        var sends = Enumerable.Range(0, EmailLimits.SendsPerCompanyPerDay + 1).Select(i => Send(to: $"r{i}@acme.ee")).ToArray();
        foreach (var send in sends)
        {
            await worker.HandleAsync(rig.Request(send), Ct);
        }

        var held = sends[200];
        var scope = new ReadScope(Tenant, Company, rig.Kernel, rig.Kernel, rig.Kernel.Explainer());

        clock.Now = Day1.AddMinutes(10);
        var item = Assert.Single(await new EmailQueueSource { Clock = clock }.ItemsAsync(scope, Ct));
        Assert.Equal(
            ("email:" + held.CommandId.ToString("D"), "Email of SI-1 to r200@acme.ee held: daily sending limit reached", (string?)null, "waiting"),
            (item.Id, item.Title, item.Command, item.Status));

        // Held, not stuck: after 30 minutes the item still names the limit.
        clock.Now = Day1.AddHours(2);
        Assert.Equal("Email of SI-1 to r200@acme.ee held: daily sending limit reached", Assert.Single(await new EmailQueueSource { Clock = clock }.ItemsAsync(scope, Ct)).Title);

        clock.Now = new DateTimeOffset(2026, 11, 21, 6, 0, 0, TimeSpan.Zero);
        await worker.HandleAsync(rig.Requested(held.CommandId), Ct);

        Assert.Empty(await new EmailQueueSource { Clock = clock }.ItemsAsync(scope, Ct));
    }

    // --- E49, E50: the seller's e-mail is the Reply-To (in the company details since #282) ----------------------

    [Theory]
    [InlineData("not an email")]
    [InlineData("arved@demo")]
    [InlineData("Arved <arved@demo.ee>")]
    [InlineData("a@demo.ee\r\nBcc: x@evil.ee")]
    public void E49_the_profile_refuses_an_invalid_e_mail(string email) =>
        Scenario.For(AllModules()).GivenExecuted(NewCompany(), ApplyPack()).When(new SetCompanyDetails(Id(), CompanyName, Email: email))
            .ThenRefused(FinanceErrors.CompanyEmailInvalid, "email");

    [Theory]
    [InlineData("arved@demo.ee")]
    [InlineData(null)]
    public void E49_a_valid_or_no_e_mail_is_accepted(string? email)
    {
        var result = Scenario.For(AllModules()).GivenExecuted(NewCompany(), ApplyPack()).When(new SetCompanyDetails(Id(), CompanyName, Email: email));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    [ContractName("test.save-legacy-profile")]
    [Label("en", "Save a profile as an older release did")]
    [Label("et", "Salvesta profiil nagu vanem versioon")]
    public sealed record SaveLegacyProfile(Guid CommandId, [Label("en", "E-mail"), Label("et", "E-post")] string Email) : Command(CommandId);

    /// <summary>Stands in for data saved before E49: a profile whose e-mail was never checked.</summary>
    private sealed class LegacyProfileModule : IModule
    {
        public string Name => "test-legacy-profile";

        public void Register(IModuleBuilder builder) =>
            builder.Handle<SaveLegacyProfile>((command, reads) => Decision.Save(
                DocumentStreams.CompanyProfile(reads.Context.Company),
                new CompanyDocumentProfile(DocumentLanguages.Et, null, null, command.Email, null, null, [], 1)));
    }

    [Fact]
    public void E50_a_stored_invalid_profile_e_mail_is_left_out_as_reply_to()
    {
        var rendering = Rendered();
        var send = Send();

        var result = Scenario.For([.. AllModules(), new LegacyProfileModule()])
            .GivenExecuted(NewCompany(), ApplyPack(), NewCustomer(), V1Invoice(), rendering, new SaveLegacyProfile(Id(), "not an email")) // #282: a legacy seller blocks posting, so SI-1 was posted before
            .When(send);

        var requested = Assert.IsType<DocumentEmailRequested>(Assert.Single(result.Executed.Events).Event);
        Assert.Null(requested.ReplyTo);
        Assert.Equal(To, requested.To);
    }

    // --- E51: deferrals are given up by time --------------------------------------------------------------

    [Fact]
    public async Task E51_a_deferred_message_is_retried_without_an_attempt_limit_and_given_up_24_hours_after_its_request()
    {
        var clock = new TestClock(Day1);
        var rig = await RigAsync(clock);
        rig.Transport.Answer = _ => new EmailSendResult(EmailSendOutcome.MessageRejected, Code: 451, Detail: "451 4.3.0 Try again later", Permanent: false);
        var send = Send();
        var trigger = rig.Request(send);
        var retries = new EmailRetries(maxAttempts: 2) { Clock = clock };

        foreach (var after in new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromHours(1), TimeSpan.FromHours(12), TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59) })
        {
            clock.Now = trigger.CommittedAt + after;
            await Assert.ThrowsAsync<EmailTransportException>(() => retries.HandleAsync(rig.Worker, trigger, Ct));
            Assert.Equal(EmailStatus.Requested, Message(rig.Kernel, send.CommandId)!.Status);
        }

        clock.Now = trigger.CommittedAt + EmailRetries.GiveUpAfter;
        var outcome = await retries.HandleAsync(rig.Worker, trigger, Ct);

        Assert.Equal(TimeSpan.FromHours(24), EmailRetries.GiveUpAfter);
        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Failed, send.CommandId), outcome);
        Assert.Equal(6, rig.Transport.Calls.Count);
        var failed = Assert.IsType<EmailFailed>(rig.MessageEvents(send.CommandId)[^1]);
        Assert.Equal(EmailErrors.SendFailed, failed.Code);
        Assert.Contains("451 4.3.0 Try again later", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task E51_a_deferred_recipient_is_given_up_by_time_too()
    {
        var clock = new TestClock(Day1);
        var rig = await RigAsync(clock);
        rig.Transport.Answer = e => new EmailSendResult(EmailSendOutcome.RecipientRejected, Recipient: e.To[0].Address, Code: 450, Detail: "450 4.2.1 Mailbox busy", Permanent: false);
        var trigger = rig.Request(Send());
        var retries = new EmailRetries(maxAttempts: 1) { Clock = clock };

        clock.Now = trigger.CommittedAt.AddHours(2);
        await Assert.ThrowsAsync<EmailTransportException>(() => retries.HandleAsync(rig.Worker, trigger, Ct));
        clock.Now = trigger.CommittedAt.AddHours(25);
        var outcome = await retries.HandleAsync(rig.Worker, trigger, Ct);

        Assert.Equal(EmailOutcomeKind.Failed, outcome.Kind);
        Assert.DoesNotContain(rig.Kernel.Log, e => e.Event is EmailAddressFlagged);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(9, 512)]
    [InlineData(10, 900)]
    [InlineData(40, 900)]
    public void E51_the_wait_doubles_from_the_poll_interval_up_to_15_minutes(int failures, int seconds)
    {
        Assert.Equal(TimeSpan.FromMinutes(15), EmailRetries.MaxBackoff);
        Assert.Equal(TimeSpan.FromSeconds(seconds), EmailRetries.Backoff(TimeSpan.FromSeconds(2), failures));
    }

    // --- E52: never resend after the transport accepted ---------------------------------------------------------

    /// <summary>A kernel that fails the next command of a type once (the database went away after the transport accepted).</summary>
    private sealed class FlakyKernel(InMemoryKernel inner) : IKernel
    {
        public Type? FailNext { get; set; }

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            if (FailNext is { } type && plan.Commands.Any(c => c.GetType() == type))
            {
                FailNext = null;
                throw new IOException("The database connection was lost.");
            }

            return inner.ExecuteAsync(context, plan, cancellationToken);
        }
    }

    [Fact]
    public async Task E52_when_recording_sent_fails_the_next_attempt_records_it_without_sending_again()
    {
        var rig = await RigAsync();
        var flaky = new FlakyKernel(rig.Kernel) { FailNext = typeof(RecordEmailSent) };
        var worker = new DocumentEmailWorker(flaky, rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant);
        var send = Send();
        var trigger = rig.Request(send);

        await Assert.ThrowsAnyAsync<Exception>(() => worker.HandleAsync(trigger, Ct));
        Assert.Single(rig.Transport.Calls);
        Assert.DoesNotContain(rig.Kernel.Log, e => e.Event is EmailSent);

        var outcome = await worker.HandleAsync(trigger, Ct);

        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Sent, send.CommandId), outcome);
        Assert.Single(rig.Transport.Calls);
        Assert.Equal(new EmailSent(send.CommandId, "fake", "fake-1"), Assert.Single(rig.Kernel.Log, e => e.Event is EmailSent).Event);
    }

    [Fact]
    public async Task E52_through_the_retries_the_lost_recording_is_transient_and_the_message_is_not_sent_twice()
    {
        var rig = await RigAsync();
        var flaky = new FlakyKernel(rig.Kernel) { FailNext = typeof(RecordEmailSent) };
        var worker = new DocumentEmailWorker(flaky, rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant);
        var trigger = rig.Request(Send());
        var retries = new EmailRetries(maxAttempts: 1);

        await Assert.ThrowsAsync<IOException>(() => retries.HandleAsync(worker, trigger, Ct));
        var outcome = await retries.HandleAsync(worker, trigger, Ct);

        Assert.Equal(EmailOutcomeKind.Sent, outcome.Kind);
        Assert.Single(rig.Transport.Calls);
    }

    [Fact]
    public async Task E52_a_bounce_whose_recording_failed_is_recorded_later_without_sending_again()
    {
        var rig = await RigAsync();
        rig.Transport.Answer = FakeEmailTransport.RecipientRefused;
        var flaky = new FlakyKernel(rig.Kernel) { FailNext = typeof(RecordEmailDeliveryStatus) };
        var worker = new DocumentEmailWorker(flaky, rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant);
        var send = Send();
        var trigger = rig.Request(send);

        await Assert.ThrowsAnyAsync<Exception>(() => worker.HandleAsync(trigger, Ct));
        rig.Transport.Answer = null; // were it asked again it would accept: it must not be asked
        var outcome = await worker.HandleAsync(trigger, Ct);

        Assert.Equal(EmailOutcomeKind.Bounced, outcome.Kind);
        Assert.Single(rig.Transport.Calls);
        Assert.Equal(EmailStatus.HardBounce, Message(rig.Kernel, send.CommandId)!.Status);
    }

    // --- E58: a sent message is never recorded as failed ---------------------------------------------------

    /// <summary>
    /// A kernel that refuses recording <c>email.sent</c> <see cref="Refusals"/> times with a real, non-transient refusal
    /// (the inner kernel gets the record for an unknown message and answers <c>email.unknown-message</c>).
    /// </summary>
    private sealed class RefusingKernel(InMemoryKernel inner) : IKernel
    {
        public int Refusals { get; set; }

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            if (Refusals > 0 && plan.Commands.Any(c => c is RecordEmailSent))
            {
                Refusals--;
                var refused = plan.Commands.Select(c => c is RecordEmailSent sent ? sent with { CommandId = Guid.NewGuid(), MessageId = Guid.NewGuid() } : c).ToArray();
                return inner.ExecuteAsync(context, CommandPlan.Of(refused), cancellationToken);
            }

            return inner.ExecuteAsync(context, plan, cancellationToken);
        }
    }

    [Fact]
    public async Task E58_when_recording_sent_is_refused_the_retries_never_record_a_failure_and_never_send_again()
    {
        var rig = await RigAsync();
        var refusing = new RefusingKernel(rig.Kernel) { Refusals = 6 };
        var worker = new DocumentEmailWorker(refusing, rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant);
        var send = Send();
        var trigger = rig.Request(send);
        var retries = new EmailRetries(maxAttempts: 2);

        for (var attempt = 1; attempt <= 6; attempt++)
        {
            try
            {
                var outcome = await retries.HandleAsync(worker, trigger, Ct);
                Assert.NotEqual(EmailOutcomeKind.Failed, outcome.Kind);
            }
#pragma warning disable CA1031 // the attempt may rethrow to be retried; what matters is what was recorded
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            Assert.DoesNotContain(rig.Kernel.Log, e => e.Event is EmailFailed);
            Assert.Equal(EmailStatus.Requested, Message(rig.Kernel, send.CommandId)!.Status);
        }

        var recorded = await retries.HandleAsync(worker, trigger, Ct);

        Assert.Equal(new EmailOutcome(EmailOutcomeKind.Sent, send.CommandId), recorded);
        Assert.Single(rig.Transport.Calls);
        Assert.Equal(EmailStatus.Sent, Message(rig.Kernel, send.CommandId)!.Status);
        Assert.DoesNotContain(rig.Kernel.Log, e => e.Event is EmailFailed);
    }

    [Fact]
    public async Task E58_giving_up_on_an_accepted_message_records_no_failure()
    {
        var rig = await RigAsync();
        var refusing = new RefusingKernel(rig.Kernel) { Refusals = 1 };
        var worker = new DocumentEmailWorker(refusing, rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant);
        var send = Send();
        var trigger = rig.Request(send);
        await Assert.ThrowsAnyAsync<Exception>(() => worker.HandleAsync(trigger, Ct));

        try
        {
            var outcome = await worker.GiveUpAsync(trigger, new InvalidOperationException("recording refused"), Ct);
            Assert.NotEqual(EmailOutcomeKind.Failed, outcome.Kind);
        }
#pragma warning disable CA1031 // refusing to give up by throwing is allowed too
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        Assert.DoesNotContain(rig.Kernel.Log, e => e.Event is EmailFailed);
        Assert.Single(rig.Transport.Calls);
    }

    // --- E59: outcomes out of order ---------------------------------------------------------------------

    [Theory]
    [InlineData("bounce", "sent")]
    [InlineData("failure", "sent")]
    [InlineData("bounce", "delivered")]
    public async Task E59_a_later_message_sent_before_the_earlier_ones_problem_arrives_prevents_its_queue_item(string problem, string later)
    {
        var clock = new TestClock(Day1);
        var kernel = RenderedKernel(clock);
        var m1 = Send(to: "a@bounce.test");
        var m2 = Send(to: "b@acme.ee");
        Ok(kernel, m1);
        clock.Now = Day1.AddMinutes(1);
        Ok(kernel, m2);
        clock.Now = Day1.AddMinutes(2);
        Ok(kernel, new RecordEmailSent(Id(), m2.CommandId, "fake", "fake-2"));
        if (later == "delivered")
        {
            Ok(kernel, new RecordEmailDeliveryStatus(Id(), m2.CommandId, EmailDeliveryStatus.Delivered));
        }

        clock.Now = Day1.AddMinutes(3);
        Ok(kernel, problem == "bounce"
            ? new RecordEmailDeliveryStatus(Id(), m1.CommandId, EmailDeliveryStatus.HardBounce, Bounce550)
            : new RecordEmailFailure(Id(), m1.CommandId, EmailErrors.SendFailed, "451 later"));

        var items = await new EmailQueueSource { Clock = clock }.ItemsAsync(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), Ct);

        Assert.Empty(items);
    }

    [Fact]
    public async Task E59_a_message_requested_earlier_and_sent_does_not_prevent_the_later_ones_item()
    {
        // The counter-case: m1 is requested and sent first, m2 (requested after it) bounces: m2's item stays.
        var clock = new TestClock(Day1);
        var kernel = RenderedKernel(clock);
        var m1 = Send(to: "b@acme.ee");
        var m2 = Send(to: "a@bounce.test");
        Ok(kernel, m1);
        clock.Now = Day1.AddMinutes(1);
        Ok(kernel, m2);
        clock.Now = Day1.AddMinutes(2);
        Ok(kernel, new RecordEmailDeliveryStatus(Id(), m2.CommandId, EmailDeliveryStatus.HardBounce, Bounce550));
        clock.Now = Day1.AddMinutes(3);
        Ok(kernel, new RecordEmailSent(Id(), m1.CommandId, "fake", "fake-1"));

        var items = await new EmailQueueSource { Clock = clock }.ItemsAsync(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), Ct);

        Assert.Equal(["email:" + m2.CommandId.ToString("D")], items.Select(i => i.Id).ToArray());
    }

    // --- E53: stuck messages are visible ---------------------------------------------------------------

    [Fact]
    public async Task E53_a_message_still_requested_after_30_minutes_is_a_queue_item_until_it_is_sent()
    {
        var clock = new TestClock(Day1);
        var kernel = RenderedKernel(clock);
        var send = Send(to: "a@acme.ee");
        Ok(kernel, send);
        var source = new EmailQueueSource { Clock = clock };
        var scope = new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer());

        clock.Now = Day1.AddMinutes(29);
        Assert.Empty(await source.ItemsAsync(scope, Ct));

        clock.Now = Day1.AddMinutes(30);
        var item = Assert.Single(await source.ItemsAsync(scope, Ct));
        Assert.Equal(TimeSpan.FromMinutes(30), EmailQueueSource.StuckAfter);
        Assert.Equal(
            new QueueItemResponse("email:" + send.CommandId.ToString("D"), "Email of SI-1 to a@acme.ee not sent yet: check the mail server settings", null, new QueueActor("system", "Email"), Day1.AddMinutes(30), "waiting"),
            item);
        Assert.Empty(await source.ItemsAsync(new ReadScope(Tenant, OtherCompany, kernel, kernel, kernel.Explainer()), Ct));

        clock.Now = Day1.AddMinutes(40);
        Ok(kernel, new RecordEmailSent(Id(), send.CommandId, "fake", "fake-1"));
        Assert.Empty(await source.ItemsAsync(scope, Ct));
    }

    [Fact]
    public async Task E53_a_stuck_message_that_then_fails_is_one_failed_item()
    {
        var clock = new TestClock(Day1);
        var kernel = RenderedKernel(clock);
        var send = Send(to: "a@acme.ee");
        Ok(kernel, send);
        clock.Now = Day1.AddHours(24);
        Ok(kernel, new RecordEmailFailure(Id(), send.CommandId, EmailErrors.SendFailed, "451 later"));

        var items = await new EmailQueueSource { Clock = clock }.ItemsAsync(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), Ct);

        var item = Assert.Single(items);
        Assert.Equal(("Email of SI-1 to a@acme.ee could not be sent", "email.send", Day1.AddHours(24)), (item.Title, item.Command, item.CreatedAt));
    }

    [Fact]
    public async Task E53_E54_stuck_and_failed_items_together_are_newest_first()
    {
        var clock = new TestClock(Day1);
        var kernel = RenderedKernel(clock);
        DocumentsTestData.Given(kernel, V1Invoice(), Rendered("SI-2"));
        var failed = Send(to: "f@bounce.test", documentNo: "SI-2");
        Ok(kernel, failed);
        clock.Now = Day1.AddMinutes(5);
        Ok(kernel, new RecordEmailDeliveryStatus(Id(), failed.CommandId, EmailDeliveryStatus.HardBounce, Bounce550));
        clock.Now = Day1.AddMinutes(10);
        var stuck = Send(to: "s@acme.ee");
        Ok(kernel, stuck);

        clock.Now = Day1.AddHours(2);
        var items = await new EmailQueueSource { Clock = clock }.ItemsAsync(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), Ct);

        Assert.Equal(
            ["email:" + stuck.CommandId.ToString("D"), "email:" + failed.CommandId.ToString("D")],
            items.Select(i => i.Id).ToArray());
    }

    // --- E56: email.list needs the document type with the number -------------------------------------------

    [Fact]
    public async Task E56_filtering_by_number_without_type_is_refused_with_a_typed_error()
    {
        var kernel = RenderedKernel();
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == EmailReadNames.MessagesQuery);
        var scope = new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer());

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() =>
            query.Read(scope, new QueryRequest(new Dictionary<string, string> { ["documentNo"] = "SI-1" }, null, 50), Ct));

        Assert.Equal((EmailErrors.ListDocumentTypeRequired, "documentType"), (refused.Error.Code, refused.Error.Field));
    }

    [Fact]
    public async Task E56_a_type_alone_lists_that_types_messages()
    {
        var kernel = RenderedKernel();
        Ok(kernel, Send());
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == EmailReadNames.MessagesQuery);
        var scope = new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer());

        var invoices = await query.Read(scope, new QueryRequest(new Dictionary<string, string> { ["documentType"] = DocumentTypes.SalesInvoice }, null, 50), Ct);
        var memos = await query.Read(scope, new QueryRequest(new Dictionary<string, string> { ["documentType"] = DocumentTypes.SalesCreditMemo }, null, 50), Ct);

        Assert.Single(invoices.Rows);
        Assert.Empty(memos.Rows);
    }
}
