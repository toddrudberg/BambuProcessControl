using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using BambuProcessControl;

var folder = Path.Combine(Path.GetTempPath(), "BambuProcessControl-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var failures = 0;
var count = 0;
try
{
    Run("Structural comparison handles arrays, nested values, missing/null and types", () =>
    {
        var a = Parse("""{"a":["1","2"],"b":{"x":1,"y":2},"null":null,"type":"1","same":[1,{"x":true}]}""");
        var b = Parse("""{"a":["2","1","3"],"b":{"y":2,"x":1},"type":1,"same":[1,{"x":true}]}""");
        var diffs = Project.Compare(a, b);
        Assert(diffs.Select(d => d.Parameter).SequenceEqual(new[] { "a", "null", "type" }), "Unexpected comparison");
    });
    Run("CSV escapes commas, quotes and newlines and refuses replacement", () =>
    {
        var path = Path.Combine(folder, "diff.csv");
        Project.WriteCsv(path, new[] { new Difference("a", "x,\"y\"\nz", "<missing>") });
        var text = File.ReadAllText(path);
        Assert(text.Contains("\"x,\"\"y\"\"\nz\""), "CSV escaping");
        Throws(() => Project.WriteCsv(path, []));
    });
    Run("Selective transfer preserves all unrelated values, binary entries and metadata slots", () =>
    {
        var (source, destination) = Pair("selective");
        var beforeSource = File.ReadAllBytes(source);
        var beforeDestination = File.ReadAllBytes(destination);
        var output = Path.Combine(folder, "selective-output.3mf");
        var changes = Project.Transfer(source, destination, output, ["wall_loops", "sparse_infill_density"]);
        Assert(changes.Count == 3, "Expected two values plus override metadata");
        var actual = Project.Read(output);
        Assert(actual["wall_loops"]!.GetValue<string>() == "10", "Scalar transfer");
        Assert(JsonNode.DeepEquals(actual["sparse_infill_density"], JsonNode.Parse("[\"25%\",\"30%\"]")), "Array transfer");
        Assert(actual["enable_support"]!.GetValue<string>() == "0", "Unselected override changed");
        Assert(actual[Project.MetadataKey]![1]!.GetValue<string>() == "destination machine metadata", "Machine metadata changed");
        Assert(actual[Project.MetadataKey]![2]!.GetValue<string>() == "destination filament metadata", "Filament metadata changed");
        Assert(Project.Overrides(actual).SequenceEqual(new[] { "enable_support", "wall_loops", "sparse_infill_density" }), "Override union");
        Assert(beforeSource.SequenceEqual(File.ReadAllBytes(source)) && beforeDestination.SequenceEqual(File.ReadAllBytes(destination)), "Input modified");
        Project.Verify(source, destination, output, ["wall_loops", "sparse_infill_density"]);
        Throws(() => Project.Transfer(source, destination, output, ["wall_loops"]));
        Throws(() => Project.Transfer(source, destination, source, ["wall_loops"]));
        Throws(() => Project.Transfer(source, destination, destination, ["wall_loops"]));
    });
    Run("Metadata-only restoration reports the metadata change", () =>
    {
        var source = Make("metadata-source", """{"wall_loops":"10","different_settings_to_system":["wall_loops",""]}""");
        var destination = Make("metadata-destination", """{"wall_loops":"10","different_settings_to_system":["",""]}""");
        var changes = Project.Transfer(source, destination, Path.Combine(folder, "metadata-output.3mf"), ["wall_loops"]);
        Assert(changes.Count == 1 && changes[0].Parameter == Project.MetadataKey, "Missing metadata-only change");
    });
    Run("Rejects unsafe, unknown, inherited, missing, empty and duplicate selections", () =>
    {
        var (source, destination) = Pair("blocked");
        foreach (var selected in new string[][] { ["machine_start_gcode"], ["printer_model"], ["filament_settings_id"],
                     ["post_process"], ["unknown_future_process"], ["layer_height"], [], ["wall_loops", "wall_loops"], [null!] })
        {
            var output = Path.Combine(folder, "blocked-output.3mf");
            Throws(() => Project.Transfer(source, destination, output, selected));
            Assert(!File.Exists(output), "Invalid transfer left an output");
        }
        var missing = Make("missing-destination", """{"different_settings_to_system":[""]}""");
        Throws(() => Project.Transfer(source, missing, Path.Combine(folder, "missing-output.3mf"), ["wall_loops"]));
    });
    Run("Rejects missing, malformed and duplicate settings and ZIP entries", () =>
    {
        foreach (var json in new[] { "{", "[]", "{\"a\":1,\"a\":2}", "{\"a\":{\"b\":1,\"b\":2}}" })
        {
            var path = Make(Guid.NewGuid().ToString("N"), json);
            Throws(() => Project.Read(path));
        }
        var missing = Path.Combine(folder, "empty.3mf");
        using (var zip = ZipFile.Open(missing, ZipArchiveMode.Create)) zip.CreateEntry("unrelated");
        Throws(() => Project.Read(missing));
        var duplicate = Make("duplicate", "{}");
        using (var zip = ZipFile.Open(duplicate, ZipArchiveMode.Update)) zip.CreateEntry(Project.SettingsPath);
        Throws(() => Project.Read(duplicate));
        foreach (var json in new[] { "{}", "{\"different_settings_to_system\":[]}", "{\"different_settings_to_system\":[null]}", "{\"different_settings_to_system\":[1]}" })
            Throws(() => Project.Overrides(Parse(json)));
    });
    Run("Verification detects payload, setting and inventory tampering", () =>
    {
        var (source, destination) = Pair("tamper");
        foreach (var kind in new[] { "payload", "settings", "inventory" })
        {
            var output = Path.Combine(folder, kind + "-output.3mf");
            Project.Transfer(source, destination, output, ["wall_loops"]);
            using (var zip = ZipFile.Open(output, ZipArchiveMode.Update))
            {
                if (kind == "inventory") zip.CreateEntry("extra");
                else
                {
                    var entry = zip.GetEntry(kind == "payload" ? "3D/model.model" : Project.SettingsPath)!;
                    using var stream = entry.Open();
                    stream.SetLength(0);
                    stream.Write(Encoding.UTF8.GetBytes(kind == "payload" ? "tampered" : "{}"));
                }
            }
            Throws(() => Project.Verify(source, destination, output, ["wall_loops"]));
        }
    });
    Run("Shared model exposes all parameters and guards every selection path", () =>
    {
        var (source, destination) = Pair("model");
        var session = ComparisonSession.Load(source, destination);
        Assert(session.Rows.Count == 9, "All parameters must remain visible, including metadata and unsafe source overrides");
        var wall = session.Rows.Single(r => r.Name == "wall_loops");
        Assert(wall.IsLostOverride && wall.IsEligible && wall.Category == ParameterCategory.Process, "Lost override classification");
        foreach (var row in session.Rows.Where(r => !r.IsEligible))
        {
            row.IsSelected = true;
            Assert(!row.IsSelected, "Read-only row accepted selection: " + row.Name);
        }
        session.SelectLost();
        Assert(session.SelectedCount == 2 && session.SelectedChangeCount == 2, "Select lost included blocked values");
        session.ClearSelection();
        session.SelectDifferences();
        Assert(session.SelectedCount == 3 && session.SelectedChangeCount == 3, "Eligible differences incorrect");
        Assert(session.Preview().Count == 4, "Preview omits metadata or selected values");
        Assert(session.ComparisonReport(false).Count == 9 && session.ComparisonReport(true).Count == 3, "Report selection incorrect");
        Assert(session.Rows.Single(r => r.Name == "filament_settings_id").Category == ParameterCategory.Filament, "Filament category");
        Assert(session.Rows.Single(r => r.Name == "machine_start_gcode").Category == ParameterCategory.Machine, "G-code category");
        Assert(ParameterCatalog.Category("support_interface_filament") == ParameterCategory.Process, "Support slot classified as profile");
        Assert(ParameterCatalog.Label("unknown_future_process") == "", "Invented unknown label");
    });
    Run("Selection import is atomic, CLI-compatible and rejects every invalid name", () =>
    {
        var (source, destination) = Pair("import");
        var session = ComparisonSession.Load(source, destination);
        session.ImportSelection("[\"wall_loops\"]");
        foreach (var invalid in new[] { "[\"enable_support\",\"machine_start_gcode\"]", "[\"wall_loops\",\"wall_loops\"]", "[null]", "[]", "null", "{}", "[\"unknown\"]", "[\"layer_height\"]" })
        {
            Throws(() => session.ImportSelection(invalid));
            Assert(session.Selection.SequenceEqual(new[] { "wall_loops" }), "Invalid import partially modified selection");
        }
        var exported = Encoding.UTF8.GetString(session.ExportSelection());
        session.ClearSelection();
        session.ImportSelection(exported);
        Assert(session.Selection.SequenceEqual(new[] { "wall_loops" }), "Selection round trip failed");
    });
    Run("Filters and searches do not alter transfer selection or comparison reports", () =>
    {
        var (source, destination) = Pair("filters");
        var session = ComparisonSession.Load(source, destination);
        session.SelectDifferences();
        Assert(session.Rows.Count(r => ComparisonSession.Matches(r, ParameterFilter.Selected, "")) == 3, "Selected filter");
        Assert(session.Rows.Count(r => ComparisonSession.Matches(r, ParameterFilter.Process, "wall loops")) == 1, "Mapped label search");
        Assert(session.Rows.Count(r => ComparisonSession.Matches(r, ParameterFilter.All, "30%")) == 1, "Complete array value search");
        Assert(session.Rows.Count(r => ComparisonSession.Matches(r, ParameterFilter.Filament, "")) == 1, "Filament filter");
        Assert(session.Rows.Count(r => ComparisonSession.Matches(r, ParameterFilter.Machine, "")) == 3, "Machine filter");
        Assert(session.Rows.All(r => !ComparisonSession.Matches(r, ParameterFilter.All, "not present")), "Empty search results");
        Assert(session.SelectedCount == 3 && session.ComparisonReport(false).Count == 9, "Filtering changed selection or hid export rows");
        var result = session.Generate(Path.Combine(folder, "filtered-output.3mf"));
        Assert(result.Changes.Count == 4 && result.Report.Contains("Verified "), "Independent generation verification");
    });
    Run("Shared model counts metadata-only restoration without inflating value changes", () =>
    {
        var source = Make("same-source", """{"wall_loops":"10","different_settings_to_system":["wall_loops",""]}""");
        var destination = Make("same-destination", """{"wall_loops":"10","different_settings_to_system":["",""]}""");
        var session = ComparisonSession.Load(source, destination);
        session.SelectLost();
        Assert(session.SelectedCount == 1 && session.SelectedChangeCount == 0, "Metadata-only counts");
        Assert(session.Rows.Single(r => r.Name == "wall_loops").Status.Contains("same value"), "Metadata-only status");
        Assert(session.Preview().Single().Parameter == Project.MetadataKey, "Metadata-only preview");
    });
    Run("Changed input archives require a fresh comparison before generation", () =>
    {
        var (source, destination) = Pair("stale");
        var session = ComparisonSession.Load(source, destination);
        session.SelectLost();
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Update)) zip.CreateEntry("changed-after-comparison");
        var output = Path.Combine(folder, "stale-output.3mf");
        Throws(() => session.Generate(output));
        Assert(!File.Exists(output), "Stale comparison created an output");
    });
    if (args.Length == 2)
    {
        Run("Production fixture: restores 23 lost overrides and preserves the X2D archive", () =>
        {
            var source = Project.Read(args[0]);
            var destination = Project.Read(args[1]);
            var missing = Project.Overrides(source).Except(Project.Overrides(destination), StringComparer.Ordinal).ToArray();
            Assert(Project.Overrides(source).Count == 26 && missing.Length == 23, "Unexpected fixture override counts");
            var output = Path.Combine(folder, "production.3mf");
            var changes = Project.Transfer(args[0], args[1], output, missing);
            Assert(changes.Count == 24, "Expected 23 parameter changes plus metadata");
            Assert(Project.Overrides(Project.Read(output)).Count == 26, "Expected 26 final overrides");
            var session = ComparisonSession.Load(args[0], args[1]);
            Assert(session.SourceSummary.PrinterModel.Contains("H3C") && session.DestinationSummary.PrinterModel.Contains("X2D"), "Summary printer fields");
            Assert(session.DestinationSummary.StudioVersion == "02.09.02.65" && session.DestinationSummary.NozzleDiameter.Contains("0.4"), "Summary metadata");
            session.SelectLost();
            Assert(session.SelectedCount == 23 && session.SelectedChangeCount == 23, "Desktop production selection differs from CLI");
            Assert(session.Preview().Count == 24, "Production preview count");
            var desktopResult = session.Generate(Path.Combine(folder, "production-shared.3mf"));
            Assert(Project.Compare(Project.Read(output), Project.Read(desktopResult.OutputPath)).Count == 0, "Shared desktop and CLI transfer settings differ");
        });
    }
    Console.WriteLine($"{count - failures}/{count} tests passed.");
    return failures == 0 ? 0 : 1;
}
finally
{
    Directory.Delete(folder, true);
}

void Run(string name, Action test)
{
    count++;
    try { test(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failures++; Console.Error.WriteLine("FAIL " + name + ": " + ex); }
}
static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
static void Throws(Action action)
{
    try { action(); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException) { return; }
    throw new Exception("Expected failure");
}
static JsonObject Parse(string json) => (JsonObject)JsonNode.Parse(json)!;
string Make(string name, string json)
{
    var path = Path.Combine(folder, name + ".3mf");
    using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
    using (var writer = new StreamWriter(archive.CreateEntry(Project.SettingsPath).Open())) writer.Write(json);
    var model = archive.CreateEntry("3D/model.model");
    model.ExternalAttributes = 32;
    using (var stream = model.Open()) stream.Write(new byte[] { 0, 1, 255, 128, 42 });
    using (var writer = new StreamWriter(archive.CreateEntry("Metadata/plate_1.gcode").Open())) writer.Write("destination gcode");
    archive.CreateEntry("empty/");
    return path;
}
(string Source, string Destination) Pair(string prefix)
{
    var source = Make(prefix + "-source", """
        {"wall_loops":"10","sparse_infill_density":["25%","30%"],"enable_support":"1","layer_height":"0.2",
         "printer_model":"H3C","machine_start_gcode":"source","filament_settings_id":["source"],"post_process":"source",
         "different_settings_to_system":["wall_loops;sparse_infill_density;enable_support;machine_start_gcode;printer_model;filament_settings_id;post_process","source machine","source filament"]}
        """);
    var destination = Make(prefix + "-destination", """
        {"wall_loops":"2","sparse_infill_density":["15%"],"enable_support":"0","layer_height":"0.3",
         "printer_model":"X2D","machine_start_gcode":"destination","filament_settings_id":["destination"],"post_process":"destination",
         "different_settings_to_system":["enable_support","destination machine metadata","destination filament metadata"]}
        """);
    return (source, destination);
}
