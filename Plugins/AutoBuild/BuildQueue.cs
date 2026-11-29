using System.Text.Json;

namespace AutoBuild;

internal sealed record BuildEntry(string Path, BuildPlan? Plan, string? Error)
{
    internal string Name => Plan?.Name ?? System.IO.Path.GetFileName(Path);
}

internal sealed class BuildQueue
{
    private readonly List<BuildEntry> entries = [];

    internal IReadOnlyList<BuildEntry> Entries => entries;
    internal BuildPlan? Main => entries.FirstOrDefault()?.Plan;

    internal BuildPlan[] LaterPlans => entries.Skip(1).Select(entry => entry.Plan).OfType<BuildPlan>().ToArray();

    internal void Restore(IReadOnlyList<string>? paths, string? legacyPath)
    {
        entries.Clear();
        IReadOnlyList<string> saved = paths is { Count: > 0 } ? paths : string.IsNullOrWhiteSpace(legacyPath) ? [] : [legacyPath];
        foreach (var path in saved)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var entry = Read(path);
            if (Find(entry.Path) < 0) entries.Add(entry);
        }
    }

    internal BuildEntry Import(string path)
    {
        var entry = Read(path);
        if (entry.Plan == null) return entry;
        int index = Find(entry.Path);
        if (index < 0) entries.Add(entry);
        else entries[index] = entry;
        return entry;
    }

    internal void Move(int index, int destination)
    {
        if (index == destination) return;
        var entry = entries[index];
        entries.RemoveAt(index);
        entries.Insert(destination, entry);
    }

    internal void RemoveAt(int index) => entries.RemoveAt(index);

    private int Find(string path) => entries.FindIndex(e => StringComparer.OrdinalIgnoreCase.Equals(e.Path, path));

    private static BuildEntry Read(string file)
    {
        string path = file.Trim().Trim('"').Trim();
        try
        {
            if (path.Length == 0) throw new FormatException("Выберите файл .build.");
            path = Path.GetFullPath(path);
            return new(path, BuildFile.Load(path), null);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or FormatException or JsonException)
        {
            return new(path, null, ex.Message);
        }
    }
}
