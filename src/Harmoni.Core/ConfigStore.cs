using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Harmoni.Core;

public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() }
    };

    public string Directory { get; }
    public string ConfigPath => Path.Combine(Directory, "config.json");
    public ConfigStore(string? dir = null)
    {
        Directory = dir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Harmoni");
    }

    /// <summary>Loads config; a corrupt file is moved aside (config.json.bad) and defaults are used.</summary>
    public ConfigBundle Load()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return Defaults();
            var b = JsonSerializer.Deserialize<ConfigBundle>(File.ReadAllText(ConfigPath), Json);
            if (b == null) throw new InvalidDataException("empty config");
            return Normalize(b);
        }
        catch (Exception e)
        {
            Log.Error("Config load failed, starting with defaults", e);
            try { File.Move(ConfigPath, ConfigPath + ".bad", true); } catch { }
            return Defaults();
        }
    }

    public void Save(ConfigBundle b)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(b, Json));
        File.Move(tmp, ConfigPath, true);                 // atomic replace: a crash never leaves a half-written config
    }

    public static ConfigBundle Defaults()
    {
        var b = new ConfigBundle();
        b.Profiles.Add(new Profile { Name = "Default" });
        b.Settings.ActiveProfileId = b.Profiles[0].Id;
        return b;
    }

    public static ConfigBundle Normalize(ConfigBundle b)
    {
        b.Settings ??= new AppSettings(); b.Profiles ??= new();
        b.Settings.Sanitize();
        foreach (var p in b.Profiles) p.Sanitize();
        // unique ids / names
        var seen = new HashSet<Guid>();
        foreach (var p in b.Profiles) if (!seen.Add(p.Id)) p.Id = Guid.NewGuid();
        if (b.Profiles.Count == 0) b.Profiles.Add(new Profile { Name = "Default" });
        if (b.Settings.ActiveProfileId == null || b.Profiles.All(p => p.Id != b.Settings.ActiveProfileId))
            b.Settings.ActiveProfileId = b.Profiles[0].Id;
        return b;
    }

    // ---- import / export ----
    public static void ExportConfig(ConfigBundle b, string path) => File.WriteAllText(path, JsonSerializer.Serialize(b, Json));

    public static ConfigBundle ImportConfig(string path)
    {
        var b = JsonSerializer.Deserialize<ConfigBundle>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("empty file");
        if (b.App != "Harmoni") throw new InvalidDataException("not a Harmoni configuration file");
        if (b.Version > 1) throw new InvalidDataException("configuration was made by a newer Harmoni version");
        return Normalize(b);
    }

    public static void ExportProfile(Profile p, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(new ConfigBundle { Settings = new AppSettings(), Profiles = { p } }, Json));

    /// <summary>Imports profiles from a profile file or a full config file; every imported profile gets a fresh id and a unique name.</summary>
    public static List<Profile> ImportProfiles(string path, IEnumerable<Profile> existing)
    {
        var b = JsonSerializer.Deserialize<ConfigBundle>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("empty file");
        if (b.App != "Harmoni") throw new InvalidDataException("not a Harmoni file");
        if (b.Version > 1) throw new InvalidDataException("file was made by a newer Harmoni version");
        var names = new HashSet<string>(existing.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        var result = new List<Profile>();
        foreach (var p in b.Profiles ?? new())
        {
            p.Sanitize(); p.Id = Guid.NewGuid();
            var baseName = p.Name; int n = 2;
            while (!names.Add(p.Name)) p.Name = $"{baseName} ({n++})";
            result.Add(p);
        }
        return result;
    }
}
