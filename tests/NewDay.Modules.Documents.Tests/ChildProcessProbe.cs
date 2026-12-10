using System.Diagnostics;
using System.Runtime.CompilerServices;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Runs a template through <see cref="DocumentTemplateEngine.Check"/> and <see cref="DocumentTemplateEngine.Render"/>
/// in a child process (this test assembly started again with <see cref="Variable"/> set), so a template that overflows
/// the stack ends that process, not the test host. The child prints the error codes and exits 0 when it got that far.
/// </summary>
internal static class ChildProcessProbe
{
    /// <summary>The variable naming the file with the template body; set only in the child.</summary>
    public const string Variable = "NEWDAY_TEMPLATE_PROBE";

#pragma warning disable CA2255 // The test assembly is an executable; the initializer only acts in the child process.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RunWhenChild()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } file)
        {
            return;
        }

        var body = File.ReadAllText(file);
        var check = DocumentTemplateEngine.Check(DocumentTypes.SalesInvoice, new TemplateContent(body));
        var render = DocumentTemplateEngine.Render(new TemplateContent(body), V1Model(), Settings());
        Console.WriteLine("check=" + string.Join(",", check.Select(e => e.Code)) + ";render=" + string.Join(",", render.Errors.Select(e => e.Code)));
        Console.Out.Flush();
        Environment.Exit(0);
    }

    /// <summary>Checks and renders <paramref name="body"/> in a child process; its exit code and output.</summary>
    public static async Task<(int ExitCode, string Output)> RunAsync(string body)
    {
        var file = Path.Combine(Path.GetTempPath(), "newday-probe-" + Guid.NewGuid().ToString("N") + ".liquid");
        await File.WriteAllTextAsync(file, body, Ct);
        try
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } dotnet ? dotnet : "dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add(typeof(ChildProcessProbe).Assembly.Location);
            start.Environment[Variable] = file;
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(Ct);
            var errors = process.StandardError.ReadToEndAsync(Ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output + await errors);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
