using System.Text.Json;

namespace RynthV;

public sealed class Settings
{
    public string Voice { get; set; } = "";
    public string Dictionary { get; set; } = "";
    public string Language { get; set; } = "mandarin";
    public string PitchMode { get; set; } = "natural";

    private static string FileName => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RynthV.CSharp", "synthesis.json");

    public static Settings Load()
    {
        if (File.Exists(FileName))
        {
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(FileName));
            if (settings is not { Voice: not null, Dictionary: not null, Language: not null, PitchMode: not null })
                throw new InvalidDataException($"无法读取合成设置 {FileName}");
            return settings;
        }
        // Optional workstation settings are local only. No model is distributed.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string file = Path.Combine(dir.FullName, "voice.local.json");
            if (!File.Exists(file)) continue;
            var local = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(file))
                ?? throw new InvalidDataException("无效的本地声库设置");
            local.Voice = Path.GetFullPath(local.Voice, dir.FullName);
            if (!string.IsNullOrWhiteSpace(local.Dictionary))
                local.Dictionary = Path.GetFullPath(local.Dictionary, dir.FullName);
            return local;
        }
        return new Settings();
    }

    public void Save()
    {
        var folder = Path.GetDirectoryName(FileName)!;
        Directory.CreateDirectory(folder);
        string tmp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, this, new JsonSerializerOptions { WriteIndented = true });
            File.Move(tmp, FileName, true);
        }
        finally { File.Delete(tmp); }
    }
}

public sealed record RenderOptions(string Voice, string? Dictionary, string Language,
    string PitchMode, uint Seed = 5489);
