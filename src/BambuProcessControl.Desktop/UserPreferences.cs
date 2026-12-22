using System.IO;
using System.Text.Json;

namespace BambuProcessControl.Desktop;

public sealed class UserPreferences
{
    public double Width { get; set; } = 1380;
    public double Height { get; set; } = 940;
    public bool Maximized { get; set; }
    public string SourceDirectory { get; set; } = "";
    public string DestinationDirectory { get; set; } = "";
    public string OutputDirectory { get; set; } = "";
    public string ReportDirectory { get; set; } = "";
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BambuProcessControl", "desktop.json");

    public static UserPreferences Load(string path)
    {
        try
        {
            var result = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllBytes(path)) ?? new();
            if (!double.IsFinite(result.Width) || result.Width < 1080 || result.Width > 10000) result.Width = 1380;
            if (!double.IsFinite(result.Height) || result.Height < 760 || result.Height > 10000) result.Height = 940;
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(this, Project.Pretty));
    }
}
