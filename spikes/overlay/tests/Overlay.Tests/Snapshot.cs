using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Overlay.Tests;

/// <summary>
/// Compares generated JSON with a committed file under Snapshots/. Set UPDATE_SNAPSHOTS=1 to
/// rewrite them; a missing snapshot is written and the test fails, so a new one gets reviewed.
/// </summary>
internal static class Snapshot
{
    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Render(JsonNode node) => node.ToJsonString(Pretty).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

    public static void Match(string name, JsonNode node, [CallerFilePath] string source = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(source)!, "Snapshots", name + ".json");
        var actual = Render(node);
        var update = Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1";
        if (update || !File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var existed = File.Exists(path);
            File.WriteAllText(path, actual);
            if (!update || !existed) Assert.Fail($"Snapshot {name} written to {path}; review and commit it.");
            return;
        }
        var expected = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal(expected, actual);
    }
}
