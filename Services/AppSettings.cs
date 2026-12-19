using System.Text.Json;

namespace FileMaster.Services;

/// <summary>Tiny settings file in %LOCALAPPDATA%\FileMaster\settings.json (currently just the preview view mode).</summary>
public static class AppSettings
{
    private sealed record Dto(string? PreviewView);

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileMaster", "settings.json");

    public static string PreviewView { get; set; } = "Large";

    public static void Load()
    {
        try
        {
            var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(FilePath));
            if (!string.IsNullOrWhiteSpace(dto?.PreviewView)) PreviewView = dto.PreviewView;
        }
        catch
        {
            // first run or unreadable file: keep the defaults
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Dto(PreviewView)));
        }
        catch
        {
            // settings are a convenience, never fail an action because of them
        }
    }
}
