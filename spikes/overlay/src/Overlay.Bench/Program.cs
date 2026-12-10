using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Overlay;
using Overlay.Contracts;
using Overlay.Fields;
using Overlay.Tenancy;
using Testcontainers.PostgreSql;

// Measures the custom-field overlay: merge + validate per command (cold and cached), memory per
// tenant, and the database side (overlay load, command insert with the version check, and a
// concurrent add-field storm). Run in Release: dotnet run -c Release --project src/Overlay.Bench
var noDb = args.Contains("--no-db");
var tenants = ArgValue("--tenants", 1000);
var iterations = ArgValue("--iterations", 20000);
var inv = CultureInfo.InvariantCulture;

Console.WriteLine($"Custom-field overlay benchmark — {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC, .NET {Environment.Version}, {Environment.ProcessorCount} cores, {(Debugger.IsAttached ? "debugger" : "no debugger")}");
Console.WriteLine();

// 1. Static schema generation (once per process).
var first = Stopwatch.StartNew();
foreach (var t in StaticSchemas.CommandTypes) _ = StaticSchemas.For(t);
first.Stop();
Row("static schemas, first touch (7 commands, incl. STJ warm-up)", first.Elapsed.TotalMilliseconds, "ms");
Print("static schema export, warm, per command", Measure(200, 2000, () => StaticSchemas.Generate(typeof(PostSalesInvoice))));

// 2. Overlay compile from 20 definitions (what a cache miss costs besides the DB read).
var defsJson = JsonSerializer.Serialize(Samples.Definitions(), StaticSchemas.Json);
List<FieldDefinition> FreshDefs() => JsonSerializer.Deserialize<List<FieldDefinition>>(defsJson, StaticSchemas.Json)!;
Print("overlay compile, 20 fields (deserialize + compile)", Measure(200, 3000, () => new TenantOverlay("t", 20, FreshDefs())));

// 3. Merge of one command schema into a fresh overlay (cold) vs cached lookup.
var defs = FreshDefs();
Print("merge PostSalesInvoice schema, cold (build + serialize)", Measure(200, 3000, () => new TenantOverlay("t", 20, defs).CommandSchemaUtf8(typeof(PostSalesInvoice)), subtract: () => new TenantOverlay("t", 20, defs)));
var overlay = new TenantOverlay("t", 20, defs);
Row("merged PostSalesInvoice schema size (UTF-8, compact)", overlay.CommandSchemaUtf8(typeof(PostSalesInvoice)).Length / 1024.0, "KiB");
Print("merged schema bytes, cached", Measure(1000, iterations, () => overlay.CommandSchemaUtf8(typeof(PostSalesInvoice))));
Print("merged schema as a JsonObject (parse of cached bytes)", Measure(200, 3000, () => overlay.CommandSchema(typeof(PostSalesInvoice))));
var cache = new OverlayCache();
cache.Offer(overlay);
Print("cache lookup (tenant -> overlay)", Measure(1000, iterations, () => cache.TryGet("t", out _)));

// 4. Validation per command, cached overlay.
var invoice = Samples.Invoice();
var customer = Samples.Customer(1);
Print("validate PostSalesInvoice (3 lines, 14 values)", Measure(2000, iterations, () => CommandValidator.Validate(invoice, overlay)));
Print("validate CreateCustomer (4 values + 2 defaults)", Measure(2000, iterations, () => CommandValidator.Validate(customer, overlay)));
Print("cached path total: lookup + validate invoice", Measure(2000, iterations, () =>
{
    cache.TryGet("t", out var o);
    return CommandValidator.Validate(invoice, o);
}));

// 5. Comparison: a general JSON Schema validator on the whole merged command (NJsonSchema).
var invoiceJson = JsonSerializer.Serialize(invoice, StaticSchemas.Json);
var schemaText = overlay.CommandSchema(typeof(PostSalesInvoice)).ToJsonString();
Print("NJsonSchema: parse merged schema (per tenant)", Measure(20, 300, () => NJsonSchema.JsonSchema.FromJsonAsync(schemaText).GetAwaiter().GetResult()));
var nj = NJsonSchema.JsonSchema.FromJsonAsync(schemaText).GetAwaiter().GetResult();
if (nj.Validate(invoiceJson).Count != 0) throw new InvalidOperationException("sample invoice invalid for NJsonSchema");
Print("NJsonSchema: validate whole invoice JSON", Measure(200, Math.Min(iterations, 5000), () => nj.Validate(invoiceJson)));

// 6. Memory per tenant.
Console.WriteLine();
MeasureMemory(tenants, defsJson);

if (!noDb) await DatabaseAsync();
return;

async Task DatabaseAsync()
{
    Console.WriteLine();
    Console.WriteLine("Database (PostgreSQL 17, Testcontainers, local Docker)");
    await using var container = new PostgreSqlBuilder("postgres:17").Build();
    await container.StartAsync();
    await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { MaxPoolSize = 64 }.ConnectionString);
    var store = new TenantStore("bench", source);
    await store.MigrateAsync();
    var dbCache = new OverlayCache();
    foreach (var add in Samples.TwentyFields)
    {
        var r = await store.ExecuteSchemaCommandAsync(add, dbCache);
        if (!r.Decision.Accepted) throw new InvalidOperationException(add.Name);
    }

    Print("cold: load overlay from DB (20 fields) + compile", await MeasureAsync(50, 1000, () => store.LoadOverlayAsync()));
    var i = 0;
    Print("customer.create, cached overlay + versioned insert", await MeasureAsync(200, 3000, async () =>
    {
        var r = await store.CreateCustomerAsync(Samples.Customer(1_000_000 + i++), dbCache);
        if (!r.Committed) throw new InvalidOperationException(string.Join("; ", r.Errors));
    }));
    var j = 0;
    Print("baseline: same insert, no validation, no version check", await MeasureAsync(200, 3000, async () =>
    {
        await using var conn = await source.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand(
            "insert into customer (customer_no, name, currency, custom, schema_version) values (@no, 'n', 'EUR', @c::jsonb, 20)", conn, tx);
        cmd.Parameters.AddWithValue("no", $"B{j++}");
        cmd.Parameters.AddWithValue("c", customer.Custom!.ToJsonString());
        await cmd.ExecuteNonQueryAsync();
        await tx.CommitAsync();
    }));
    dbCache.Clear();
    var k = 0;
    Print("customer.create, cold cache every time (load + compile + validate + insert)", await MeasureAsync(50, 1000, async () =>
    {
        dbCache.Clear();
        var r = await store.CreateCustomerAsync(Samples.Customer(2_000_000 + k++), dbCache);
        if (!r.Committed) throw new InvalidOperationException(string.Join("; ", r.Errors));
    }));

    await StormAsync(container.GetConnectionString(), "storm", disableCheck: false);
    await StormAsync(container.GetConnectionString(), "storm_nocheck", disableCheck: true);
}

async Task StormAsync(string adminConnectionString, string database, bool disableCheck)
{
    // Concurrent add-field storm against a fresh tenant: 4 schema writers add 25 fields each
    // (half of them required with a default) while 16 command writers on two "processes"
    // insert customers. Run once as built and once with the commit-time check disabled, to show
    // the audit catches what the check prevents.
    await using (var adminDb = NpgsqlDataSource.Create(adminConnectionString))
    await using (var c = adminDb.CreateCommand($"create database {database}"))
        await c.ExecuteNonQueryAsync();
    var cs = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = database, MaxPoolSize = 64 }.ConnectionString;
    await using var db = NpgsqlDataSource.Create(cs);
    var store = new TenantStore(database, db) { DisableVersionCheck = disableCheck };
    await store.MigrateAsync();
    var a = new OverlayCache();
    var b = new OverlayCache();
    const int adders = 4, fieldsEach = 25, writers = 16, commandsEach = 150;
    var labels = new Labels("Silt", "Label");
    long committed = 0, refused = 0, revalidations = 0, mismatches = 0;
    var sw = Stopwatch.StartNew();
    var tasks = new List<Task>();
    for (var w = 0; w < adders; w++)
    {
        var ww = w;
        tasks.Add(Task.Run(async () =>
        {
            for (var f = 0; f < fieldsEach; f++)
                await store.ExecuteSchemaCommandAsync(new AddField(Entities.Customer, $"f{ww}_{f}", labels, FieldType.Number,
                    f % 2 == 0 ? new FieldConstraints(Max: 100, Scale: 0) : new FieldConstraints(Required: true, Max: 100, Scale: 0), Default: f % 2 == 0 ? null : 1), a);
        }));
    }
    for (var w = 0; w < writers; w++)
    {
        var ww = w;
        tasks.Add(Task.Run(async () =>
        {
            var rnd = new Random(ww);
            for (var n = 0; n < commandsEach; n++)
            {
                // One in five carries no values: valid under any overlay, so a stale one reaches the insert.
                var custom = n % 5 == 0 ? new JsonObject() : new JsonObject { [$"f{rnd.Next(adders)}_{rnd.Next(fieldsEach)}"] = rnd.Next(0, 101) };
                var r = await store.CreateCustomerAsync(new CreateCustomer($"S{ww}-{n}", "n", null, "EUR", custom), ww % 2 == 0 ? a : b);
                Interlocked.Add(ref revalidations, r.Revalidations);
                Interlocked.Add(ref mismatches, r.InsertMismatches);
                if (r.Committed) Interlocked.Increment(ref committed); else Interlocked.Increment(ref refused);
            }
        }));
    }
    await Task.WhenAll(tasks);
    sw.Stop();

    // The property: each row was validated against the schema version its insert statement saw
    // (recorded by a trigger), and so its stored value is valid at that version, defaults applied.
    var history = await store.HistoryAsync();
    int wrongVersion = 0, invalidAtInsert = 0;
    var rows = await store.CustomersAsync();
    foreach (var row in rows)
    {
        if (row.SchemaVersion != row.VersionAtInsert) wrongVersion++;
        var at = new TenantOverlay(database, row.VersionAtInsert, SchemaDecider.Latest(history.Where(d => d.SchemaVersion <= row.VersionAtInsert)));
        var stored = new CreateCustomer(row.CustomerNo, "n", null, "EUR", row.Custom);
        var missingDefault = at.Entity(Entities.Customer).Active.Any(f => f.Definition.Default is not null && !row.Custom.ContainsKey(f.Name));
        if (!CommandValidator.Validate(stored, at).IsValid || missingDefault) invalidAtInsert++;
    }
    Console.WriteLine();
    Console.WriteLine($"add-field storm{(disableCheck ? " WITH THE VERSION CHECK DISABLED" : "")}: {adders * fieldsEach} add-fields and {writers * commandsEach} commands in {sw.Elapsed.TotalSeconds.ToString("0.00", inv)} s");
    Console.WriteLine($"  committed {committed}, refused (field did not exist yet) {refused}, revalidations {revalidations} (caught at insert: {mismatches})");
    Console.WriteLine($"  rows {rows.Count}: validated at a version other than the insert saw: {wrongVersion}; invalid for the schema at insert (incl. missing defaults): {invalidAtInsert}");
}

void MeasureMemory(int count, string json)
{
    GC.Collect(2, GCCollectionMode.Forced, true, true);
    GC.WaitForPendingFinalizers();
    GC.Collect(2, GCCollectionMode.Forced, true, true);
    var before = GC.GetTotalMemory(true);
    // Each tenant's definitions are deserialized separately, so no strings are shared (as when loaded from each tenant's database).
    var definitions = new List<FieldDefinition>[count];
    for (var t = 0; t < count; t++)
        definitions[t] = JsonSerializer.Deserialize<List<FieldDefinition>>(json, StaticSchemas.Json)!;
    var defsOnly = GC.GetTotalMemory(true);
    var overlays = new TenantOverlay[count];
    for (var t = 0; t < count; t++)
        overlays[t] = new TenantOverlay($"tenant-{t}", 20, definitions[t]);
    var compiled = GC.GetTotalMemory(true);
    foreach (var o in overlays)
        foreach (var t in new[] { typeof(CreateCustomer), typeof(CreateItem), typeof(PostSalesInvoice) })
            _ = o.CommandSchema(t);
    var merged = GC.GetTotalMemory(true);
    GC.KeepAlive(overlays);
    GC.KeepAlive(definitions);
    double PerTenantKiB(long bytes) => bytes / (double)count / 1024.0;
    Row($"memory, {count} tenants x 20 fields: definitions only, per tenant", PerTenantKiB(defsOnly - before), "KiB");
    Row("memory per tenant: definitions + compiled validators", PerTenantKiB(compiled - before), "KiB");
    Row("memory per tenant: + field/entity schemas + 3 merged command schemas", PerTenantKiB(merged - before), "KiB");
    Row($"memory, all {count} tenants, everything", (merged - before) / 1024.0 / 1024.0, "MiB");

    // Where the validator memory goes: the one tenant-defined pattern, by regex engine.
    Row("memory per regex, NonBacktracking, after first match", RegexKiB(count, System.Text.RegularExpressions.RegexOptions.NonBacktracking), "KiB");
    Row("memory per regex, interpreted (backtracking), after first match", RegexKiB(count, System.Text.RegularExpressions.RegexOptions.None), "KiB");
}

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static double RegexKiB(int count, System.Text.RegularExpressions.RegexOptions options)
{
    var b0 = GC.GetTotalMemory(true);
    var regexes = new System.Text.RegularExpressions.Regex[count];
    for (var r = 0; r < count; r++)
    {
        regexes[r] = new System.Text.RegularExpressions.Regex("^[A-Z][0-9]{2,5}$", options | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        regexes[r].IsMatch("G4711");
    }
    var b1 = GC.GetTotalMemory(true);
    GC.KeepAlive(regexes);
    return (b1 - b0) / (double)count / 1024.0;
}

static int ArgValue(string name, int fallback)
{
    var args = Environment.GetCommandLineArgs();
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? int.Parse(args[i + 1], CultureInfo.InvariantCulture) : fallback;
}

static Stats Measure<T>(int warmup, int n, Func<T> action, Func<object>? subtract = null)
{
    for (var w = 0; w < warmup; w++) { _ = action(); _ = subtract?.Invoke(); }
    var samples = new double[n];
    var sub = new double[n];
    var alloc = GC.GetAllocatedBytesForCurrentThread();
    for (var s = 0; s < n; s++)
    {
        var t0 = Stopwatch.GetTimestamp();
        _ = action();
        samples[s] = Stopwatch.GetElapsedTime(t0).TotalMicroseconds;
    }
    var bytes = (GC.GetAllocatedBytesForCurrentThread() - alloc) / (double)n;
    if (subtract is not null)
    {
        var a2 = GC.GetAllocatedBytesForCurrentThread();
        for (var s = 0; s < n; s++)
        {
            var t0 = Stopwatch.GetTimestamp();
            _ = subtract();
            sub[s] = Stopwatch.GetElapsedTime(t0).TotalMicroseconds;
        }
        bytes -= (GC.GetAllocatedBytesForCurrentThread() - a2) / (double)n;
        Array.Sort(sub);
    }
    Array.Sort(samples);
    double P(double[] x, double p) => x[Math.Min(x.Length - 1, (int)(p * x.Length))];
    return subtract is null
        ? new Stats(P(samples, 0.5), P(samples, 0.95), P(samples, 0.99), samples.Average(), bytes, "µs")
        : new Stats(P(samples, 0.5) - P(sub, 0.5), P(samples, 0.95) - P(sub, 0.95), P(samples, 0.99) - P(sub, 0.99), samples.Average() - sub.Average(), bytes, "µs");
}

static async Task<Stats> MeasureAsync(int warmup, int n, Func<Task> action)
{
    for (var w = 0; w < warmup; w++) await action();
    var samples = new double[n];
    for (var s = 0; s < n; s++)
    {
        var t0 = Stopwatch.GetTimestamp();
        await action();
        samples[s] = Stopwatch.GetElapsedTime(t0).TotalMicroseconds;
    }
    Array.Sort(samples);
    double P(double p) => samples[Math.Min(samples.Length - 1, (int)(p * samples.Length))];
    return new Stats(P(0.5), P(0.95), P(0.99), samples.Average(), double.NaN, "µs");
}

static void Print(string name, Stats s) =>
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{name,-78} p50 {s.P50,9:0.0} {s.Unit}  p95 {s.P95,9:0.0}  p99 {s.P99,9:0.0}  mean {s.Mean,9:0.0}{(double.IsNaN(s.Bytes) ? "" : $"  alloc {s.Bytes,8:0} B/op")}"));

static void Row(string name, double value, string unit) =>
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name,-78} {value,9:0.00} {unit}"));

internal sealed record Stats(double P50, double P95, double P99, double Mean, double Bytes, string Unit);
