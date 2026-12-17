using System.Text.Json;
using ClassManageServies.Models;

namespace ClassManageServies.Infrastructure;

public static class ConfigLoader
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static AppConfig Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppConfig();
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppConfig>(json, JsonOpts) ?? new AppConfig();
        }
        catch
        {
            return new AppConfig();
        }
    }

    public static void Save(AppConfig config, string path)
    {
        var json = JsonSerializer.Serialize(config, JsonOpts);
        File.WriteAllText(path, json);
    }
}

/// <summary>轻量 JSON 文件存储，用于抓拍索引、会话记录等。</summary>
public static class JsonStore
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static T Load<T>(string path, Func<T> defaultValue) where T : class
    {
        try
        {
            if (!File.Exists(path)) return defaultValue();
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Opts) ?? defaultValue();
        }
        catch
        {
            return defaultValue();
        }
    }

    /// <summary>原子写入：先写临时文件再替换，避免进程崩溃时留下半截 JSON。</summary>
    public static void Save<T>(string path, T value)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Opts));
        File.Move(tmp, path, overwrite: true);
    }
}
