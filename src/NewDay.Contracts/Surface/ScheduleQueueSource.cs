using NewDay.Kernel;

namespace NewDay.Contracts;

// STUB (#740, #741, docs/specs/slice-2/currencies.md §8.2): public signatures only, so the tests compile and fail.

/// <summary>
/// A code's English catalogue text filled from args (spec currencies §8 decision 9): the same catalogue the UI
/// metadata's <c>messages</c> are built from. <c>{name}</c> and <c>{name:kind}</c> take the arg's raw invariant value; an
/// optional part <c>[…]</c> is shown only when it has all its args; a missing arg fills as empty text; a code without a
/// text gives the code itself.
/// </summary>
public sealed class ErrorTexts
{
    private ErrorTexts()
    {
    }

    /// <summary>The texts of the codes the catalog's modules declare.</summary>
    /// <param name="catalog">The installed modules.</param>
    public static ErrorTexts For(ModuleCatalog catalog) => throw new NotImplementedException("#741: ErrorTexts.For");

    /// <summary>The English text of <paramref name="code"/> filled from <paramref name="args"/>; the code itself when it has no text.</summary>
    /// <param name="code">The error code.</param>
    /// <param name="args">The args by name, or null.</param>
    public string Fill(string code, IReadOnlyDictionary<string, string>? args) => throw new NotImplementedException("#741: ErrorTexts.Fill");
}

/// <summary>
/// The home queue's schedule items (spec currencies §8 decisions 5–8, #740): one item <c>schedule:{code}</c> per
/// schedule whose latest occurrence was refused while it is open. Reads only.
/// </summary>
/// <param name="texts">The catalogue texts the titles are built from.</param>
public sealed class ScheduleQueueSource(ErrorTexts texts) : IQueueSource
{
    private readonly ErrorTexts _texts = texts ?? throw new ArgumentNullException(nameof(texts));

    /// <inheritdoc />
    public Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("#740: ScheduleQueueSource.ItemsAsync" + (_texts is null ? "" : ""));
}
