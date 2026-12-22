using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BambuProcessControl;

public sealed record Difference(string Parameter, string Source, string Destination);

public static class Project
{
    public const string SettingsPath = "Metadata/project_settings.config";
    public const string MetadataKey = "different_settings_to_system";
    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    // Conservative, reviewed process-only allowlist. Unknown future keys fail closed.
    // support_*_filament are process slot assignments, never filament profile data.
    public static IReadOnlySet<string> Allowed { get; } = new HashSet<string>(
        ("alternate_extra_wall bottom_shell_thickness enable_support ensure_vertical_shell_thickness " +
         "independent_support_layer_height infill_wall_overlap inner_wall_line_width interface_shells " +
         "internal_solid_infill_line_width skeleton_infill_density skeleton_infill_line_width " +
         "skin_infill_density skin_infill_line_width sparse_infill_density sparse_infill_line_width " +
         "sparse_infill_pattern support_filament support_interface_filament support_interface_pattern " +
         "support_interface_spacing support_object_xy_distance support_on_build_plate_only top_one_wall_type " +
         "top_shell_thickness tree_support_branch_angle wall_loops layer_height initial_layer_print_height " +
         "outer_wall_line_width top_surface_line_width initial_layer_line_width bottom_shell_layers " +
         "top_shell_layers outer_wall_speed inner_wall_speed sparse_infill_speed internal_solid_infill_speed " +
         "top_surface_speed initial_layer_speed support_type support_threshold_angle support_style " +
         "support_top_z_distance support_bottom_z_distance support_base_pattern support_base_pattern_spacing " +
         "support_interface_top_layers support_interface_bottom_layers seam_position enable_ironing " +
         "ironing_type ironing_flow ironing_spacing ironing_speed").Split(' '), StringComparer.Ordinal);

    public static JsonObject Read(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        Entries(archive);
        var entry = archive.GetEntry(SettingsPath) ?? throw new InvalidDataException($"Missing {SettingsPath}: {path}");
        using var stream = entry.Open();
        using var document = JsonDocument.Parse(stream);
        CheckDuplicates(document.RootElement);
        return JsonNode.Parse(document.RootElement.GetRawText()) as JsonObject
            ?? throw new InvalidDataException("Project settings must be a JSON object.");
    }

    private static void CheckDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException($"Duplicate JSON property: {property.Name}");
                CheckDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CheckDuplicates(item);
    }

    public static List<string> Overrides(JsonObject settings)
    {
        if (settings[MetadataKey] is not JsonArray array || array.Count == 0 ||
            array[0] is not JsonValue value || !value.TryGetValue<string>(out var text))
            throw new InvalidDataException($"{MetadataKey}[0] must be a semicolon-delimited string.");
        return text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToList();
    }

    public static string Value(JsonObject settings, string key) =>
        settings.TryGetPropertyValue(key, out var value) ? value?.ToJsonString() ?? "null" : "<missing>";

    public static List<Difference> Compare(JsonObject source, JsonObject destination) =>
        source.Select(p => p.Key).Union(destination.Select(p => p.Key), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Where(k => source.ContainsKey(k) != destination.ContainsKey(k) || !JsonNode.DeepEquals(source[k], destination[k]))
            .Select(k => new Difference(k, Value(source, k), Value(destination, k))).ToList();

    public static void WriteNew(string path, byte[] contents)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        stream.Write(contents);
    }

    public static void WriteCsv(string path, IReadOnlyList<Difference> differences)
    {
        static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var csv = new StringBuilder("Parameter,SourceJson,DestinationJson\r\n");
        foreach (var d in differences)
            csv.Append(Quote(d.Parameter)).Append(',').Append(Quote(d.Source)).Append(',').Append(Quote(d.Destination)).Append("\r\n");
        WriteNew(path, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray());
    }

    private static JsonObject Expected(JsonObject source, JsonObject destination, IReadOnlyList<string> selected)
    {
        if (selected.Count == 0) throw new InvalidDataException("Select at least one process override.");
        if (selected.Distinct(StringComparer.Ordinal).Count() != selected.Count)
            throw new InvalidDataException("Selection contains duplicate names.");
        var sourceOverrides = Overrides(source);
        var destinationOverrides = Overrides(destination);
        var expected = (JsonObject)destination.DeepClone();
        foreach (var key in selected)
        {
            if (key is null || !Allowed.Contains(key)) throw new InvalidDataException($"Not an allowed process parameter: {key}");
            if (!sourceOverrides.Contains(key) || !source.ContainsKey(key))
                throw new InvalidDataException($"Not a source process override with a value: {key}");
            if (!destination.ContainsKey(key)) throw new InvalidDataException($"Destination does not support parameter: {key}");
            expected[key] = source[key]?.DeepClone();
        }
        var additions = selected.Where(k => !destinationOverrides.Contains(k)).ToArray();
        if (additions.Length != 0)
        {
            destinationOverrides.AddRange(additions);
            ((JsonArray)expected[MetadataKey]!)[0] = string.Join(';', destinationOverrides);
        }
        return expected;
    }

    public static List<Difference> Transfer(string sourcePath, string destinationPath, string outputPath, IReadOnlyList<string> selected)
    {
        var output = Path.GetFullPath(outputPath);
        if (string.Equals(output, Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(output, Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase) || File.Exists(output))
            throw new IOException("Output must be a new file, distinct from both inputs.");
        var expected = Expected(Read(sourcePath), Read(destinationPath), selected);
        var temp = Path.Combine(Path.GetDirectoryName(output)!, $".bambu-{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(destinationPath, temp, false);
            using (var archive = ZipFile.Open(temp, ZipArchiveMode.Update))
            {
                var old = archive.GetEntry(SettingsPath)!;
                var timestamp = old.LastWriteTime;
                var attributes = old.ExternalAttributes;
                old.Delete();
                var entry = archive.CreateEntry(SettingsPath, CompressionLevel.Optimal);
                entry.LastWriteTime = timestamp;
                entry.ExternalAttributes = attributes;
                using var stream = entry.Open();
                JsonSerializer.Serialize(stream, expected, Pretty);
            }
            var changes = Verify(sourcePath, destinationPath, temp, selected);
            File.Move(temp, output, false);
            return changes;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static Dictionary<string, ZipArchiveEntry> Entries(ZipArchive archive)
    {
        var result = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
            if (!result.TryAdd(entry.FullName, entry)) throw new InvalidDataException($"Duplicate ZIP entry: {entry.FullName}");
        return result;
    }

    public static List<Difference> Verify(string sourcePath, string destinationPath, string outputPath, IReadOnlyList<string> selected)
    {
        var destination = Read(destinationPath);
        var expected = Expected(Read(sourcePath), destination, selected);
        var actual = Read(outputPath);
        if (!JsonNode.DeepEquals(expected, actual)) throw new InvalidDataException("Output settings do not match the selected transfer.");
        using var before = ZipFile.OpenRead(destinationPath);
        using var after = ZipFile.OpenRead(outputPath);
        var originalEntries = Entries(before);
        var outputEntries = Entries(after);
        if (!originalEntries.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(outputEntries.Keys))
            throw new InvalidDataException("Output ZIP entry inventory changed.");
        foreach (var (name, entry) in originalEntries)
        {
            var other = outputEntries[name];
            if (entry.LastWriteTime != other.LastWriteTime || entry.ExternalAttributes != other.ExternalAttributes)
                throw new InvalidDataException($"ZIP entry metadata changed: {name}");
            if (name == SettingsPath) continue;
            using var a = entry.Open();
            using var b = other.Open();
            if (entry.Length != other.Length || !SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b)))
                throw new InvalidDataException($"Unselected ZIP entry changed: {name}");
        }
        return Compare(destination, actual);
    }
}
