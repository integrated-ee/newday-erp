using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

[Collection(ManufacturingRunGroup.Name)]
public sealed class TempRows(ManufacturingRunFixture baseline)
{
    [Fact]
    public void Rows()
    {
        var run = baseline.Run;
        var company = run.Report.Company;
        var commands = run.Kernel.Audit.Where(a => a.Company == company).Select(a => a.CommandId).ToHashSet();
        var rows = new StringBuilder();
        const string Member = "\"(late|poolLate|onHand|lateBeyond)\":-?[0-9.a-z]+";
        string Hash(bool strip)
        {
            using var state = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Append(string text) => state.AppendData(Encoding.UTF8.GetBytes(text + "\n"));
            string Strip(string head, string json)
            {
                var found = Regex.Matches(json, Member);
                if (!strip || found.Count == 0 || !head.StartsWith("inventory.cost", StringComparison.Ordinal) && !head.StartsWith("record inventory.cost", StringComparison.Ordinal)) { return json; }
                rows.Append(head + " " + string.Join(" ", found.GroupBy(m => m.Groups[1].Value).Select(g => g.Key + "x" + g.Count())) + "\n");
                return Regex.Replace(Regex.Replace(json, Member + ",", ""), "," + Member, "");
            }
            foreach (var e in run.Kernel.Log.Where(e => commands.Contains(e.CommandId) && e.Stream.Key.StartsWith(company.Value.ToString("D"), StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Stream.ToString(), StringComparer.Ordinal).ThenBy(e => e.Version))
            {
                Append($"event {e.Stream}/{e.Version} {e.CommandId:D} {e.ContractName} {e.CommittedAt:O}");
                Append(Strip($"{e.Stream}/{e.Version} {e.ContractName}", KernelJson.Canonical(e.Event)));
            }
            foreach (var r in run.Kernel.RecordVersions.Where(r => commands.Contains(r.CommandId) && r.Record.Key.StartsWith(company.Value.ToString("D"), StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.Record.ToString(), StringComparer.Ordinal).ThenBy(r => r.Version))
            {
                Append($"record {r.Record}/{r.Version} {r.CommandId:D} {r.CommittedAt:O}");
                Append(Strip($"record {r.Record}/{r.Version}", KernelJson.Canonical(r.State)));
            }
            return Convert.ToHexStringLower(state.GetCurrentHash());
        }
        Assert.Fail($"report {run.Report.Fingerprints}\nfull {Hash(false)}\nstripped {Hash(true)}\n" + $"{rows.ToString().Split((char)10).Length - 1} rows");
    }
}
