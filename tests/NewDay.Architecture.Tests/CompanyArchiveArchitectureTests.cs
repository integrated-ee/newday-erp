using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md CA26 and CA48 (#699). The gate does not stop the system actor (decision 3), so every
/// piece of work that acts as the system must be classified, and a new one fails this test until it is: each actor of
/// kind system declared under <c>src/</c> (<c>new Actor("id", ActorKind.System)</c> or <c>new("id", ActorKind.System)</c>)
/// and each hosted background service (a class deriving from <c>BackgroundService</c> or implementing
/// <c>IHostedService</c>) is listed below with its class from the spec's section 5. Some workers do two kinds of work
/// (follow events and run a pass on a timer); they carry both classes. The spec names three classes; two more are this
/// test's: <see cref="Work.ReadsOnly"/> for read contexts that commit nothing and <see cref="Work.NoCompany"/> for start-up
/// work that acts in no company. Both are open questions of the test author's report.
/// </summary>
public sealed partial class CompanyArchiveArchitectureTests
{
    /// <summary>The classes of section 5.</summary>
    [Flags]
    public enum Work
    {
        /// <summary>Answers an event that is already committed; not stopped by an archive.</summary>
        FollowsEvents = 1,

        /// <summary>Starts on its own (start-up, timer, outside service); must leave an archived company out.</summary>
        StartsOnItsOwn = 2,

        /// <summary>Part of installing a version or of the law; must reach an archived company too.</summary>
        RunsInEveryCompany = 4,

        /// <summary>A read context: commits no command (not one of the spec's classes).</summary>
        ReadsOnly = 8,

        /// <summary>Start-up work in no company, e.g. seeding identity or creating a table (not one of the spec's classes).</summary>
        NoCompany = 16,
    }

    /// <summary>Every system actor under <c>src/</c>, as "project:actor id", with its class.</summary>
    private static readonly Dictionary<string, Work> SystemActors = new(StringComparer.Ordinal)
    {
        // The scheduler (section 4).
        ["NewDay.Kernel:scheduler"] = Work.StartsOnItsOwn,

        // The kernel's personal-data maintenance (section 5, "runs in every company"), on PostgreSQL and in memory.
        ["NewDay.Kernel:kernel"] = Work.RunsInEveryCompany,
        ["NewDay.Kernel.Testing:kernel"] = Work.RunsInEveryCompany,

        // The country pack update run.
        ["NewDay.Modules.Finance:country-packs"] = Work.StartsOnItsOwn,

        // The number-series index (start-up).
        ["NewDay.Modules.Finance:number-series.index"] = Work.RunsInEveryCompany,

        // The start-up upgrade of seller details.
        ["NewDay.Modules.Documents:seller-details-upgrade"] = Work.RunsInEveryCompany,

        // Records a rendered document; sends an e-mail that was asked for.
        ["NewDay.Modules.Documents:documents.render"] = Work.FollowsEvents,
        ["NewDay.Modules.Documents:documents.email"] = Work.FollowsEvents,

        // The mailbox poll and the pass that assigns inbox addresses.
        ["NewDay.Modules.Documents:inbox.mailbox"] = Work.StartsOnItsOwn,

        // Hands a received message on (an e-invoice, a bank statement).
        ["NewDay.Modules.EInvoicing:e-invoicing.inbox"] = Work.FollowsEvents,
        ["NewDay.Modules.Banking:bank.inbox"] = Work.FollowsEvents,

        // Sends an e-invoice that was asked for; the delivery-status refresh inside the poll.
        ["NewDay.Modules.EInvoicing:e-invoicing.send"] = Work.FollowsEvents | Work.StartsOnItsOwn,

        // The e-invoice poll.
        ["NewDay.Modules.EInvoicing:e-invoicing.receive"] = Work.StartsOnItsOwn,

        // Settles the cost of a movement; the inventory cycle pass.
        ["NewDay.Modules.Inventory:inventory.costing"] = Work.FollowsEvents | Work.StartsOnItsOwn,

        // Production costing; the production period-end pass.
        ["NewDay.Modules.Manufacturing:manufacturing.costing"] = Work.FollowsEvents | Work.StartsOnItsOwn,

        // Files a tax return that was asked for.
        ["NewDay.Modules.TaxReturns:tax-returns.filing"] = Work.FollowsEvents,

        // The development seed of the demo company.
        ["NewDay.Server:seed"] = Work.StartsOnItsOwn,

        // Identity's start-up seed: tenant-level, no company in its context.
        ["NewDay.Host:seed"] = Work.NoCompany,

        // Read contexts of the read surfaces and reports.
        ["NewDay.Kernel.Abstractions:read"] = Work.ReadsOnly,
        ["NewDay.Modules.Banking:read"] = Work.ReadsOnly,
        ["NewDay.Modules.Finance:read"] = Work.ReadsOnly,
        ["NewDay.Modules.Inventory:inventory.read"] = Work.ReadsOnly,
        ["NewDay.Modules.Ledger:read"] = Work.ReadsOnly,
        ["NewDay.Modules.Manufacturing:manufacturing.read"] = Work.ReadsOnly,
        ["NewDay.Modules.Manufacturing:read"] = Work.ReadsOnly,
        ["NewDay.Modules.Orders:orders.read"] = Work.ReadsOnly,
        ["NewDay.Modules.Planning:planning.read"] = Work.ReadsOnly,
        ["NewDay.Modules.Projects:projects.read"] = Work.ReadsOnly,
        ["NewDay.Modules.Reporting:read"] = Work.ReadsOnly,
        ["NewDay.Modules.SalesAssistant:sales-assistant.read"] = Work.ReadsOnly,
        ["NewDay.Modules.TaxReturns:tax-returns.read"] = Work.ReadsOnly,
    };

    /// <summary>Every hosted background service under <c>src/</c>, as "project:class name", with its class.</summary>
    private static readonly Dictionary<string, Work> HostedServices = new(StringComparer.Ordinal)
    {
        // Checks at start that the database is migrated when Database:MigrateOnStartup is off (#666).
        ["NewDay.Host:DatabaseStartCheck"] = Work.NoCompany,
        ["NewDay.Host:IdentityStartup"] = Work.NoCompany,
        ["NewDay.Host:PersonalDataMaintenanceWorker"] = Work.RunsInEveryCompany,
        ["NewDay.Host:ScheduleWorker"] = Work.StartsOnItsOwn,

        // Renders documents (follows events) and runs the seller details upgrade at start-up.
        ["NewDay.Modules.Documents:DocumentsWorker"] = Work.FollowsEvents | Work.RunsInEveryCompany,
        ["NewDay.Modules.Documents:EmailWorkerService"] = Work.FollowsEvents,
        ["NewDay.Modules.Documents:InboxHandOnService"] = Work.FollowsEvents,

        // The mailbox poll and the address pass.
        ["NewDay.Modules.Documents:InboxMailboxService"] = Work.StartsOnItsOwn,

        // Creates the poll lease table at start-up.
        ["NewDay.Modules.EInvoicing:EInvoicePollLeaseTableStartup"] = Work.NoCompany,

        // Sends what was asked for; polls the operator and refreshes delivery statuses.
        ["NewDay.Modules.EInvoicing:EInvoicingWorker"] = Work.FollowsEvents | Work.StartsOnItsOwn,
        ["NewDay.Modules.Finance:PackUpdateService"] = Work.StartsOnItsOwn,
        ["NewDay.Modules.Finance:NumberSeriesIndexService"] = Work.RunsInEveryCompany,

        // The costing worker and the inventory cycle pass.
        ["NewDay.Modules.Inventory:CostingService"] = Work.FollowsEvents | Work.StartsOnItsOwn,

        // Production costing and the production period-end pass.
        ["NewDay.Modules.Manufacturing:ProductionCostingService"] = Work.FollowsEvents | Work.StartsOnItsOwn,
        ["NewDay.Modules.TaxReturns:TaxFilingService"] = Work.FollowsEvents,

        // The development seed.
        ["NewDay.Server:DemoCompanySeed"] = Work.StartsOnItsOwn,
    };

    [GeneratedRegex("""new\s*(?:Actor\s*)?\(\s*"(?<id>[^"]+)"\s*,\s*ActorKind\.System\s*\)""", RegexOptions.CultureInvariant)]
    private static partial Regex SystemActor();

    [GeneratedRegex("""\bclass\s+(?<name>\w+)(?<header>[^{;]*)\{""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex ClassHeader();

    [GeneratedRegex("""[:,]\s*(?:global::)?(?:Microsoft\.Extensions\.Hosting\.)?(?:BackgroundService|IHostedService|IHostedLifecycleService)\b""", RegexOptions.CultureInvariant)]
    private static partial Regex HostedBase();

    /// <summary>The C# files of every product project, with their project name.</summary>
    private static IEnumerable<(string Project, string File)> SourceFiles() =>
        Repo.ProductProjects.SelectMany(p => Repo.SourceFiles(p).Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(f => (Repo.Name(p), f)));

    private static SortedSet<string> FoundSystemActors() =>
        new(SourceFiles().SelectMany(s => SystemActor().Matches(File.ReadAllText(s.File)).Select(m => $"{s.Project}:{m.Groups["id"].Value}")), StringComparer.Ordinal);

    private static SortedSet<string> FoundHostedServices() =>
        new(SourceFiles().SelectMany(s => ClassHeader().Matches(File.ReadAllText(s.File))
            .Where(m => HostedBase().IsMatch(m.Groups["header"].Value))
            .Select(m => $"{s.Project}:{m.Groups["name"].Value}")), StringComparer.Ordinal);

    [Fact]
    public void CA48_every_system_actor_under_src_is_classified()
    {
        var found = FoundSystemActors();

        var unlisted = found.Where(a => !SystemActors.ContainsKey(a)).ToArray();
        Assert.True(unlisted.Length == 0,
            "System actors that are not classified for archived companies (spec company-archive section 5; add each to the table with its class): " + string.Join(", ", unlisted));
        var stale = SystemActors.Keys.Where(a => !found.Contains(a)).ToArray();
        Assert.True(stale.Length == 0, "Classified system actors that no longer exist (remove them from the table): " + string.Join(", ", stale));
    }

    [Fact]
    public void CA48_every_hosted_background_service_under_src_is_classified()
    {
        var found = FoundHostedServices();

        var unlisted = found.Where(s => !HostedServices.ContainsKey(s)).ToArray();
        Assert.True(unlisted.Length == 0,
            "Hosted services that are not classified for archived companies (spec company-archive section 5; add each to the table with its class): " + string.Join(", ", unlisted));
        var stale = HostedServices.Keys.Where(s => !found.Contains(s)).ToArray();
        Assert.True(stale.Length == 0, "Classified hosted services that no longer exist (remove them from the table): " + string.Join(", ", stale));
    }

    [Fact]
    public void CA48_the_scan_finds_the_workers_the_spec_names()
    {
        // Guards the scan itself: if the patterns stopped matching, the two tests above would pass on an empty set.
        var actors = FoundSystemActors();
        var services = FoundHostedServices();

        Assert.Contains("NewDay.Kernel:scheduler", actors);
        Assert.Contains("NewDay.Modules.Finance:country-packs", actors);
        Assert.Contains("NewDay.Modules.Inventory:inventory.costing", actors);
        Assert.Contains("NewDay.Host:ScheduleWorker", services);
        Assert.Contains("NewDay.Modules.Finance:PackUpdateService", services);
        Assert.Contains("NewDay.Server:DemoCompanySeed", services);
        Assert.Contains("NewDay.Host:IdentityStartup", services);
    }

    [Fact]
    public void CA48_a_new_unlisted_system_actor_or_hosted_service_would_be_found()
    {
        // The patterns match the forms a new worker would use.
        Assert.Equal("worker.new", SystemActor().Match("""public static Actor Actor { get; } = new("worker.new", ActorKind.System);""").Groups["id"].Value);
        Assert.Equal("worker.other", SystemActor().Match("""var a = new Actor("worker.other", ActorKind.System);""").Groups["id"].Value);
        var header = ClassHeader().Match("internal sealed partial class NewWorker(IServiceProvider services, ILogger<NewWorker> logger) : BackgroundService\n{");
        Assert.Equal("NewWorker", header.Groups["name"].Value);
        Assert.Matches(HostedBase(), header.Groups["header"].Value);
        Assert.DoesNotMatch(HostedBase(), ClassHeader().Match("public sealed class Plain : IDisposable {").Groups["header"].Value);
    }

    [Fact]
    public void CA26_the_kernel_commands_exempt_from_the_archive_are_exactly_the_four()
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

        var exempt = catalog.Commands.Concat(catalog.KernelCommands)
            .Where(c => Attribute.IsDefined(c.Key, typeof(AllowedInArchivedCompanyAttribute)))
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["company.archive", "company.unarchive", "person-data.erase", "person-data.export"], exempt);
    }

    [Fact]
    public void CA26_no_type_outside_the_kernel_abstractions_carries_the_exemption()
    {
        // Only kernel commands may be exempt; the catalog refuses a module command that claims it (kernel tests). This
        // guards the shipped assemblies, including types no catalog registers.
        var marked = Repo.ProductProjects
            .Select(Repo.Name)
            .Where(n => n is not "NewDay.AppHost")
            .Select(n => { try { return System.Reflection.Assembly.Load(new System.Reflection.AssemblyName(n)); } catch (FileNotFoundException) { return null; } })
            .OfType<System.Reflection.Assembly>()
            .Where(a => a != typeof(Command).Assembly)
            .SelectMany(a => { try { return a.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { return e.Types.OfType<Type>().ToArray(); } })
            .Where(t => Attribute.IsDefined(t, typeof(AllowedInArchivedCompanyAttribute), inherit: false))
            .Select(t => t.FullName)
            .ToArray();

        Assert.Empty(marked);
    }
}
