using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace XivToolsUI.Services;

public class ModOption
{
    public string Name { get; init; } = "";
    public Dictionary<string, string> Files { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public class ModGroup
{
    public string Name { get; init; } = "";
    public bool IsMulti { get; init; }
    public int Priority { get; init; }
    public List<ModOption> Options { get; init; } = new();
    public HashSet<int> Selected { get; } = new();
}

public sealed class ModSource : IDisposable
{
    public string Name { get; private init; } = "";
    public string Author { get; private init; } = "";
    public string Root { get; private init; } = "";
    public List<ModGroup> Groups { get; } = new();
    public int IgnoredGroups { get; private set; }

    private readonly Dictionary<string, string> _default = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _index = new();
    private string? _ownedDir;

    private static string StagingRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "xivtools", "merge-staging");

    static ModSource() => TryDelete(StagingRoot);

    public static ModSource Load(string path)
    {
        var root = path;
        string? owned = null;
        if (File.Exists(path)) {
            owned = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N"));
            ZipFile.ExtractToDirectory(path, owned);
            root = owned;
        }
        try {
            var src = Read(root);
            src._ownedDir = owned;
            return src;
        } catch {
            if (owned != null) TryDelete(owned);
            throw;
        }
    }

    private static ModSource Read(string root)
    {
        var metaPath = Path.Combine(root, "meta.json");
        if (!File.Exists(metaPath)) throw new InvalidDataException("No meta.json found, this is not a Penumbra mod.");

        using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
        var meta = doc.RootElement;
        var src = new ModSource { Name = Str(meta, "Name"), Author = Str(meta, "Author"), Root = root };

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            src._index[Norm(Path.GetRelativePath(root, file))] = file;

        if (meta.TryGetProperty("DefaultData", out var dd)) AddFiles(src._default, dd);
        var defaultMod = Path.Combine(root, "default_mod.json");
        if (File.Exists(defaultMod)) {
            using var d = JsonDocument.Parse(File.ReadAllText(defaultMod));
            AddFiles(src._default, d.RootElement);
        }

        if (meta.TryGetProperty("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            foreach (var g in groups.EnumerateArray()) src.AddGroup(g);
        foreach (var gf in Directory.GetFiles(root, "group_*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) {
            using var g = JsonDocument.Parse(File.ReadAllText(gf));
            src.AddGroup(g.RootElement);
        }
        return src;
    }

    private void AddGroup(JsonElement g)
    {
        var type = Str(g, "Type");
        var multi = type == "Multi";
        if (!multi && type != "Single") { IgnoredGroups++; return; }

        var group = new ModGroup {
            Name = Str(g, "Name"), IsMulti = multi,
            Priority = g.TryGetProperty("Priority", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0,
        };
        if (g.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
            foreach (var o in opts.EnumerateArray()) {
                var option = new ModOption { Name = Str(o, "Name") };
                AddFiles(option.Files, o);
                group.Options.Add(option);
            }

        var def = g.TryGetProperty("DefaultSettings", out var ds) && ds.ValueKind == JsonValueKind.Number ? ds.GetInt64() : 0;
        for (var i = 0; i < group.Options.Count; i++)
            if (multi ? (def >> i & 1) == 1 : def == i) group.Selected.Add(i);
        Groups.Add(group);
    }

    private static void AddFiles(Dictionary<string, string> into, JsonElement owner)
    {
        if (!owner.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Object) return;
        foreach (var f in files.EnumerateObject())
            if (f.Value.GetString() is { } rel) into[f.Name] = rel;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Norm(string rel) =>
        string.Join('/', rel.Split('\\', '/').Select(p => p.Trim()).Where(p => p.Length > 0)).ToLowerInvariant();

    public string? Resolve(string rel) => _index.GetValueOrDefault(Norm(rel));

    public Dictionary<string, string> ResolveFiles()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Apply(Dictionary<string, string> files)
        {
            foreach (var (game, rel) in files)
                if (Resolve(rel) is { } abs) map[game] = abs;
        }
        Apply(_default);
        foreach (var g in Groups.OrderBy(g => g.Priority))
            foreach (var i in g.Selected.OrderBy(i => i))
                Apply(g.Options[i].Files);
        return map;
    }

    public IEnumerable<string> ModelPaths() =>
        _default.Keys.Concat(Groups.SelectMany(g => g.Options.SelectMany(o => o.Files.Keys)))
            .Where(k => k.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase);

    public (ModGroup Group, int Option)? FindProvider(string gamePath)
    {
        if (_default.ContainsKey(gamePath)) return null;
        foreach (var g in Groups)
            for (var i = 0; i < g.Options.Count; i++)
                if (g.Options[i].Files.ContainsKey(gamePath)) return (g, i);
        return null;
    }

    public void Dispose()
    {
        if (_ownedDir != null) TryDelete(_ownedDir);
        _ownedDir = null;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch { }
    }
}
