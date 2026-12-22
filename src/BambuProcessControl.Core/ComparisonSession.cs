using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BambuProcessControl;

public enum ParameterCategory { Process, Filament, Machine, Other }
public enum ParameterFilter { All, Changed, Process, Filament, Machine, LostOverrides, Selected }

public sealed class ParameterRow : INotifyPropertyChanged
{
    public string Name { get; }
    public string Label { get; }
    public ParameterCategory Category { get; }
    public string SourceValue { get; }
    public string DestinationValue { get; }
    public bool IsDifferent { get; }
    public bool IsLostOverride { get; }
    public bool IsEligible { get; }
    public string EligibilityReason { get; }
    public string Status => IsLostOverride ? (IsDifferent ? "Lost override · changed" : "Lost override · same value")
        : IsDifferent ? "Changed" : "Same";
    public string SourcePreview => Preview(SourceValue);
    public string DestinationPreview => Preview(DestinationValue);
    public string SourceDetail => Detail(SourceValue);
    public string DestinationDetail => Detail(DestinationValue);
    private bool selected;
    public bool IsSelected
    {
        get => selected;
        set
        {
            var next = value && IsEligible;
            if (next == selected) return;
            selected = next;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal ParameterRow(string name, JsonObject source, JsonObject destination, ISet<string> sourceOverrides, ISet<string> destinationOverrides)
    {
        Name = name;
        Label = ParameterCatalog.Label(name);
        Category = ParameterCatalog.Category(name);
        SourceValue = Project.Value(source, name);
        DestinationValue = Project.Value(destination, name);
        IsDifferent = source.ContainsKey(name) != destination.ContainsKey(name) || !JsonNode.DeepEquals(source[name], destination[name]);
        IsLostOverride = sourceOverrides.Contains(name) && !destinationOverrides.Contains(name);
        EligibilityReason = !Project.Allowed.Contains(name) ? "Read-only: outside the reviewed process allowlist."
            : !sourceOverrides.Contains(name) ? "Read-only: not an explicit source process override."
            : !source.ContainsKey(name) ? "Read-only: source has no value."
            : !destination.ContainsKey(name) ? "Read-only: target has no value for this parameter."
            : "Eligible source process override.";
        IsEligible = Project.Allowed.Contains(name) && sourceOverrides.Contains(name) && source.ContainsKey(name) && destination.ContainsKey(name);
    }

    public Difference AsDifference() => new(Name, SourceValue, DestinationValue);
    private static string Preview(string value)
    {
        var text = value.Replace("\r", " ").Replace("\n", " ");
        return text.Length > 160 ? text[..160] + " …" : text;
    }
    private static string Detail(string value)
    {
        if (value == "<missing>") return value;
        var node = JsonNode.Parse(value);
        // Decode strings so G-code is readable. The grid/CSV retain the original JSON value.
        return node is JsonValue v && v.TryGetValue<string>(out var text) ? text : node?.ToJsonString(Project.Pretty) ?? "null";
    }
}

public static class ParameterCatalog
{
    // Explicit labels for reviewed Phase 1 mappings. No guessed labels for unknown keys.
    private static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["wall_loops"] = "Wall loops", ["layer_height"] = "Layer height",
        ["enable_support"] = "Enable support", ["sparse_infill_density"] = "Sparse infill density",
        ["sparse_infill_pattern"] = "Sparse infill pattern", ["infill_wall_overlap"] = "Infill / wall overlap",
        ["support_filament"] = "Support filament slot", ["support_interface_filament"] = "Support interface filament slot",
        ["top_shell_thickness"] = "Top shell thickness", ["bottom_shell_thickness"] = "Bottom shell thickness",
        ["inner_wall_line_width"] = "Inner wall line width", ["sparse_infill_line_width"] = "Sparse infill line width",
        ["support_interface_spacing"] = "Support interface spacing", ["support_object_xy_distance"] = "Support / object XY distance",
        ["support_on_build_plate_only"] = "Support on build plate only", ["tree_support_branch_angle"] = "Tree support branch angle"
    };
    public static string Label(string name) => Labels.GetValueOrDefault(name, "");
    public static ParameterCategory Category(string name)
    {
        if (Project.Allowed.Contains(name)) return ParameterCategory.Process;
        if (name.StartsWith("filament_", StringComparison.Ordinal) || name is "default_filament_profile" or "default_filament_colour" || name.StartsWith("override_filament_", StringComparison.Ordinal))
            return ParameterCategory.Filament;
        if (name.StartsWith("machine_", StringComparison.Ordinal) || name.StartsWith("printer_", StringComparison.Ordinal) ||
            name.StartsWith("extruder_", StringComparison.Ordinal) || name.Contains("gcode", StringComparison.OrdinalIgnoreCase) ||
            name is "nozzle_diameter" or "printable_area" or "printable_height" or "bed_exclude_area" or "post_process")
            return ParameterCategory.Machine;
        return ParameterCategory.Other;
    }
}

public sealed record ProjectSummary(string PrinterModel, string NozzleDiameter, string StudioVersion, string ProcessPreset, string LayerHeight, int OverrideCount)
{
    internal static ProjectSummary From(JsonObject settings)
    {
        string Text(string key)
        {
            if (!settings.TryGetPropertyValue(key, out var node) || node is null) return "Not recorded";
            return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node.ToJsonString();
        }
        return new(Text("printer_model"), Text("nozzle_diameter"), Text("version"), Text("print_settings_id"), Text("layer_height"), Project.Overrides(settings).Count);
    }
}

public sealed record TransferResult(string OutputPath, IReadOnlyList<Difference> Changes, string Report);

public sealed class ComparisonSession
{
    public string SourcePath { get; }
    public string DestinationPath { get; }
    public ProjectSummary SourceSummary { get; }
    public ProjectSummary DestinationSummary { get; }
    public IReadOnlyList<ParameterRow> Rows { get; }
    private readonly JsonObject source;
    private readonly JsonObject destination;
    private readonly byte[] sourceHash;
    private readonly byte[] destinationHash;
    public int SelectedCount => Rows.Count(r => r.IsSelected);
    public int SelectedChangeCount => Rows.Count(r => r.IsSelected && r.IsDifferent);
    public string[] Selection => Rows.Where(r => r.IsSelected).Select(r => r.Name).ToArray();

    private ComparisonSession(string sourcePath, string destinationPath)
    {
        SourcePath = Path.GetFullPath(sourcePath);
        DestinationPath = Path.GetFullPath(destinationPath);
        // Keep both inputs stable while reading settings and taking integrity snapshots.
        using var sourceLock = Lock(SourcePath);
        using var destinationLock = Lock(DestinationPath);
        source = Project.Read(SourcePath);
        destination = Project.Read(DestinationPath);
        sourceHash = SHA256.HashData(sourceLock);
        destinationHash = SHA256.HashData(destinationLock);
        SourceSummary = ProjectSummary.From(source);
        DestinationSummary = ProjectSummary.From(destination);
        var a = Project.Overrides(source).ToHashSet(StringComparer.Ordinal);
        var b = Project.Overrides(destination).ToHashSet(StringComparer.Ordinal);
        Rows = Array.AsReadOnly(source.Select(p => p.Key).Union(destination.Select(p => p.Key), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).Select(k => new ParameterRow(k, source, destination, a, b)).ToArray());
    }
    public static ComparisonSession Load(string sourcePath, string destinationPath) => new(sourcePath, destinationPath);
    private static FileStream Lock(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    public static bool Matches(ParameterRow row, ParameterFilter filter, string search)
    {
        var visible = filter switch
        {
            ParameterFilter.Changed => row.IsDifferent,
            ParameterFilter.Process => row.Category == ParameterCategory.Process,
            ParameterFilter.Filament => row.Category == ParameterCategory.Filament,
            ParameterFilter.Machine => row.Category == ParameterCategory.Machine,
            ParameterFilter.LostOverrides => row.IsLostOverride,
            ParameterFilter.Selected => row.IsSelected,
            _ => true
        };
        return visible && (string.IsNullOrWhiteSpace(search) || new[] { row.Name, row.Label, row.SourceValue, row.DestinationValue }
            .Any(text => text.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)));
    }
    public void SelectLost() { foreach (var row in Rows.Where(r => r.IsEligible && r.IsLostOverride)) row.IsSelected = true; }
    public void SelectDifferences() { foreach (var row in Rows.Where(r => r.IsEligible && r.IsDifferent)) row.IsSelected = true; }
    public void ClearSelection() { foreach (var row in Rows) row.IsSelected = false; }

    // Validate the entire file before changing any selection: imports are atomic.
    public void ImportSelection(string json)
    {
        var selected = JsonSerializer.Deserialize<string[]>(json) ?? throw new InvalidDataException("Selection must be a JSON array of names.");
        Project.Expected(source, destination, selected);
        var names = selected.ToHashSet(StringComparer.Ordinal);
        foreach (var row in Rows) row.IsSelected = names.Contains(row.Name);
    }
    public byte[] ExportSelection() => JsonSerializer.SerializeToUtf8Bytes(Selection, Project.Pretty);
    public IReadOnlyList<Difference> ComparisonReport(bool selectedOnly) => Rows.Where(r => !selectedOnly || r.IsSelected).Select(r => r.AsDifference()).ToArray();
    public IReadOnlyList<Difference> Preview()
        => Project.Compare(destination, Project.Expected(source, destination, Selection));

    public TransferResult Generate(string outputPath, IProgress<string>? progress = null)
    {
        var selected = Selection;
        using var sourceLock = Lock(SourcePath);
        using var destinationLock = Lock(DestinationPath);
        progress?.Report("Checking that both input archives still match the comparison…");
        if (!sourceHash.AsSpan().SequenceEqual(SHA256.HashData(sourceLock)) ||
            !destinationHash.AsSpan().SequenceEqual(SHA256.HashData(destinationLock)))
            throw new InvalidDataException("An input archive changed after comparison. Compare the files again before saving.");
        progress?.Report("Creating target archive and verifying preserved entries…");
        Project.Transfer(SourcePath, DestinationPath, outputPath, selected);
        progress?.Report("Independently verifying the generated archive…");
        using var outputLock = Lock(Path.GetFullPath(outputPath));
        var changes = Project.Verify(SourcePath, DestinationPath, outputPath, selected);
        var report = string.Join(Environment.NewLine, changes.Select(c => $"{c.Parameter}: {c.Source} -> {c.Destination}")) + Environment.NewLine +
            $"Verified {Path.GetFullPath(outputPath)}; {changes.Count} modified parameters (including override metadata).";
        return new(Path.GetFullPath(outputPath), changes.AsReadOnly(), report);
    }
}
