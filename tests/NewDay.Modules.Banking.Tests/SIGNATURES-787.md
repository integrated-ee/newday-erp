# #787 public surface the tests compile against

The tests of the #787 erratum of `docs/specs/slice-3/bank.md` (decision 28, B110–B128) were written before the
implementation. These signatures are stubs added with the tests; the implementation keeps them (or the tests change
with the spec, never to make them pass).

## `src/NewDay.Modules.Banking/BankStatementParts.cs` (new)

```csharp
public static class BankStatementParts
{
    public const int MaxLines = 500;                       // C, a module constant (not a rule slot)

    // Pure. Runs the import's stateless checks on the whole statement first (id-required, dates-invalid,
    // line-outside-period, amount-invalid, then unbalanced), with the whole statement's line indices; on any error:
    // no part. At most 500 lines: one part, the statement itself. Otherwise parts {id}~{j} by the spec's rule.
    public static BankStatementSplit Split(BankStatementData statement, int decimals);   // stub: throws NotImplementedException
}

public sealed record BankStatementSplit(IReadOnlyList<BankStatementData> Parts, IReadOnlyList<TypedError> Errors)
{
    public bool Succeeded => Errors.Count == 0;
}
```

## `src/NewDay.Modules.Banking/BankErrors.cs`

```csharp
[Text("en", "Statement has too many lines.")]
[Text("et", "Väljavõttel on liiga palju ridu.")]
public const string StatementTooManyLines = "bank-statement.too-many-lines";
```

The texts and the next step are placeholders from the spec's labels; the implementation owns them. Adding the constant
changes `contracts/ui-metadata.json`, which is regenerated with the implementation.

## The upload's test seam between parts (internal)

```csharp
// src/NewDay.Modules.Banking/BankStatementParts.cs
internal interface IStatementUploadPartHook
{
    // Called by POST /bank/statements after each part's import ran (committed or refused), before the next part or
    // statement. Resolved from the request's services; none is registered in production.
    ValueTask AfterPartAsync(StatementUploadResult part, CancellationToken cancellationToken);
}
```

`NewDay.Modules.Banking.csproj` gains `<InternalsVisibleTo Include="NewDay.Modules.Banking.Tests" />` for it. The tests
register one with `builder.Services.AddSingleton<IStatementUploadPartHook>(...)` (`BankUploadHost`), and from it block
the bank account (B117) or cancel the client's request token (B117's abort; the host's `TestServer` turns that into
`RequestAborted`).

## Unchanged contracts the tests rely on

- `StatementUploadResult` per part: `statementId` the part id, `iban`, `bankAccount`, `commandId` (null when no import
  was issued: a pre-check or helper refusal), `committed`, `errors`, `contentHash` (`BankStatementHash.Of(part)`, or the
  whole statement's on a pre-check or helper refusal), `preview` on a simulated upload.
- `StatementUploadResponse.contentHash` stays the file's hash.
- `BankStatementHash.Of(ImportBankStatement)` equals `BankStatementHash.Of(BankStatementData)` for the same statement
  (B120 seeds the event with the first and expects the pre-check to find it by the second).

## Test-only changes outside new files

- `tests/NewDay.Modules.Banking.Tests/NewDay.Modules.Banking.Tests.csproj`: `Microsoft.AspNetCore.TestHost` (already
  in `Directory.Packages.props`, MIT) for the in-memory host of the upload scenarios.
- `tests/NewDay.Modules.Documents.Inbox.Tests/HandOnTestData.cs`: `NewHandOnKernel` and `HandOnRig` take an optional
  `maxPlanFootprint` (B124's footprint bound); the default keeps every existing test as it was.
- The locked tests the spec changes: `BankLargeStatementTests` (B113), BW43 in `BankReadTests.cs` (seeded) and
  `KeyFiguresVolume.Commands` (three part imports at factor 10).
