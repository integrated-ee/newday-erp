using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>
/// The manifest check of docs/specs/demo-data.md 2.6: before anything is sent, a company that already exists under the
/// run's company id must carry, on its <c>company.create</c>, the manifest of the same options. Otherwise the run stops
/// with <c>demo.options-changed</c>, naming each option that differs with its old and new value.
/// </summary>
internal static class Manifest
{
    private static readonly string[] Options = ["scenario", "seed", "today", "scale", "months"];

    /// <param name="run">The run.</param>
    /// <param name="sources">The demo source ids of the company's <c>company.create</c>, or null when the company does not exist.</param>
    public static TypedError? Compare(DemoRun run, IReadOnlyList<string>? sources)
    {
        if (sources is null)
        {
            return null;
        }

        var old = sources.Select(Parse).FirstOrDefault(m => m is not null);
        var now = Parse(run.Manifest)!;
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        if (old is null)
        {
            args["manifest.old"] = "none";
            args["manifest.new"] = run.Manifest;
        }
        else
        {
            foreach (var option in Options)
            {
                var before = old.GetValueOrDefault(option, "none");
                var after = now[option];
                if (!string.Equals(before, after, StringComparison.Ordinal))
                {
                    args[option + ".old"] = before;
                    args[option + ".new"] = after;
                }
            }
        }

        return args.Count == 0
            ? null
            : new TypedError(
                "demo.options-changed",
                "A company of this name exists with other options or without a demo manifest; use another --company-name or the same options.",
                "--company-name",
                "same-options-as-manifest",
                args: args);
    }

    /// <summary>The options of a manifest source id, <c>{scenario}/setup?manifest&amp;seed=…&amp;today=…&amp;scale=…&amp;months=…</c>; null when it is none.</summary>
    private static Dictionary<string, string>? Parse(string sourceId)
    {
        var at = sourceId.IndexOf("/setup?manifest&", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["scenario"] = sourceId[..at] };
        foreach (var pair in sourceId[(at + "/setup?manifest&".Length)..].Split('&'))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                values[pair[..eq]] = pair[(eq + 1)..];
            }
        }

        return values;
    }
}
