using System.Text.Json;
using BambuProcessControl;

try
{
    switch (args.FirstOrDefault())
    {
        case "compare" when args.Length == 4:
        {
            var differences = Project.Compare(Project.Read(args[1]), Project.Read(args[2]));
            Project.WriteCsv(args[3], differences);
            Console.WriteLine($"Exported {differences.Count} differing parameters to {args[3]}.");
            break;
        }
        case "plan" when args.Length == 4:
        {
            var source = Project.Read(args[1]);
            var destination = Project.Read(args[2]);
            var retained = Project.Overrides(destination);
            var missing = Project.Overrides(source).Where(k => !retained.Contains(k)).ToArray();
            foreach (var key in missing)
                Console.WriteLine($"{key}: {Project.Value(destination, key)} -> {Project.Value(source, key)} [{(Project.Allowed.Contains(key) ? "supported" : "BLOCKED: not in process allowlist")}]");
            if (missing.Any(k => !Project.Allowed.Contains(k)))
                throw new InvalidDataException("Review unsupported overrides; no selection was written.");
            Project.WriteNew(args[3], JsonSerializer.SerializeToUtf8Bytes(missing, Project.Pretty));
            Console.WriteLine($"Wrote {missing.Length} missing overrides to {args[3]}. Review before transfer.");
            break;
        }
        case "transfer" when args.Length == 5:
        case "verify" when args.Length == 5:
        {
            var selected = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(args[4]))
                ?? throw new InvalidDataException("Selection must be a JSON array of parameter names.");
            var changes = args[0] == "transfer"
                ? Project.Transfer(args[1], args[2], args[3], selected)
                : Project.Verify(args[1], args[2], args[3], selected);
            foreach (var change in changes)
                Console.WriteLine($"{change.Parameter}: {change.Source} -> {change.Destination}");
            Console.WriteLine($"Verified {args[3]}; {changes.Count} modified parameters (including override metadata).");
            break;
        }
        default:
            Console.WriteLine("BambuProcessControl (.NET 10)\n" +
                "  compare <source.3mf> <destination.3mf> <new-differences.csv>\n" +
                "  plan <source.3mf> <destination.3mf> <new-selection.json>\n" +
                "  transfer <source.3mf> <destination.3mf> <new-output.3mf> <selection.json>\n" +
                "  verify <source.3mf> <destination.3mf> <output.3mf> <selection.json>\n" +
                "Selection is a JSON array of exact source process override names. Outputs must not exist.");
            return args.Length == 0 ? 0 : 2;
    }
    return 0;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}
