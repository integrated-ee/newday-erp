namespace NewDay.Kernel.Tests;

/// <summary>
/// Review of PR #860 (#813), m2: <c>ModuleCatalog.Build</c> refuses a person-only declaration that could not work, at
/// start-up rather than when a command is refused. A command only the platform issues (<c>[InternalCommand]</c>) is never
/// sent by a person, so declared person-only it could never run; a declaration whose code is not an error code would fail
/// only when the kernel refuses the command. A well-formed declaration is found by type and by contract name.
/// </summary>
public sealed class PersonOnlyCatalogTests
{
    private const string Filings = "toy-person-catalog.filing";

    [Fact]
    public void A_well_formed_declaration_builds_and_is_found_by_type_and_contract_name()
    {
        var catalog = ModuleCatalog.Build([Module(b => b.Handle<PersonCatalogFileReturn>(File).Handle<PersonCatalogNote>(File))]);

        var declaration = catalog.PersonOnly(typeof(PersonCatalogFileReturn));
        Assert.NotNull(declaration);
        Assert.Equal(("toy-person-catalog.person-required", "file-by-person"), (declaration.Code, declaration.Rule));
        Assert.Same(declaration, catalog.PersonOnly("toy-person-catalog.file-return"));
        Assert.Null(catalog.PersonOnly(typeof(PersonCatalogNote)));
        Assert.Null(catalog.PersonOnly("toy-person-catalog.note"));
    }

    [Fact]
    public void An_internal_command_declared_person_only_is_a_catalog_problem()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Module(b => b.Handle<PersonCatalogPlatformFiling>(File))]));

        var problem = Assert.Single(failure.Problems);
        Assert.Contains("'toy-person-catalog.platform-filing'", problem, StringComparison.Ordinal);
        Assert.Contains("[InternalCommand] and [RequiresSignedInPerson]", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(PersonCatalogUppercaseCode), "toy-person-catalog.uppercase-code", "Toy.Person-Required")]
    [InlineData(typeof(PersonCatalogOneSegmentCode), "toy-person-catalog.one-segment-code", "person-required")]
    [InlineData(typeof(PersonCatalogEmptyCode), "toy-person-catalog.empty-code", "")]
    public void A_declaration_whose_code_is_not_an_error_code_is_a_catalog_problem(Type command, string contractName, string code)
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Module(b => Handle(b, command))]));

        var problem = Assert.Single(failure.Problems);
        Assert.Contains($"'{contractName}'", problem, StringComparison.Ordinal);
        Assert.Contains($"with the code '{code}', which is not an error code", problem, StringComparison.Ordinal);
    }

    private static Decision File(Command command, IReadContext reads) =>
        Decision.Emit(StreamId.For(Filings, command.CommandId.ToString("N")), new PersonCatalogFiled(command.CommandId));

    private static IModuleBuilder Handle(IModuleBuilder builder, Type command) =>
        command == typeof(PersonCatalogUppercaseCode) ? builder.Handle<PersonCatalogUppercaseCode>(File)
        : command == typeof(PersonCatalogOneSegmentCode) ? builder.Handle<PersonCatalogOneSegmentCode>(File)
        : command == typeof(PersonCatalogEmptyCode) ? builder.Handle<PersonCatalogEmptyCode>(File)
        : throw new ArgumentOutOfRangeException(nameof(command), command, "Not a command of these tests.");

    private static PersonCatalogModule Module(Func<IModuleBuilder, IModuleBuilder> register) =>
        new(b => register(b.Event<PersonCatalogFiled>().Projection<PersonCatalogFiled>(Filings, (_, e) => e as PersonCatalogFiled)));

    private sealed class PersonCatalogModule(Action<IModuleBuilder> register) : IModule
    {
        public string Name => "toy-person-catalog";

        public void Register(IModuleBuilder builder) => register(builder);
    }
}

/// <summary>A filing only a person signed in now may make, with its own code and rule.</summary>
/// <param name="CommandId">The idempotency key.</param>
[RequiresSignedInPerson("toy-person-catalog.person-required", "file-by-person")]
[ContractName("toy-person-catalog.file-return")]
public sealed record PersonCatalogFileReturn(Guid CommandId) : Command(CommandId);

/// <summary>A note anyone may make.</summary>
/// <param name="CommandId">The idempotency key.</param>
[ContractName("toy-person-catalog.note")]
public sealed record PersonCatalogNote(Guid CommandId) : Command(CommandId);

/// <summary>A filing only the platform issues, declared person-only too: it could never run.</summary>
/// <param name="CommandId">The idempotency key.</param>
[InternalCommand]
[RequiresSignedInPerson]
[ContractName("toy-person-catalog.platform-filing")]
public sealed record PersonCatalogPlatformFiling(Guid CommandId) : Command(CommandId);

/// <summary>Declared with a code in capitals.</summary>
/// <param name="CommandId">The idempotency key.</param>
[RequiresSignedInPerson("Toy.Person-Required", "file-by-person")]
[ContractName("toy-person-catalog.uppercase-code")]
public sealed record PersonCatalogUppercaseCode(Guid CommandId) : Command(CommandId);

/// <summary>Declared with a code of one segment.</summary>
/// <param name="CommandId">The idempotency key.</param>
[RequiresSignedInPerson("person-required", "file-by-person")]
[ContractName("toy-person-catalog.one-segment-code")]
public sealed record PersonCatalogOneSegmentCode(Guid CommandId) : Command(CommandId);

/// <summary>Declared with an empty code.</summary>
/// <param name="CommandId">The idempotency key.</param>
[RequiresSignedInPerson("", "file-by-person")]
[ContractName("toy-person-catalog.empty-code")]
public sealed record PersonCatalogEmptyCode(Guid CommandId) : Command(CommandId);

/// <summary>A toy filing was made.</summary>
/// <param name="CommandId">The command that made it.</param>
[ContractName("toy-person-catalog.filed")]
public sealed record PersonCatalogFiled(Guid CommandId) : Event;
