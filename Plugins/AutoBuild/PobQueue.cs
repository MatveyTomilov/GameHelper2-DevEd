using System.Xml;

namespace AutoBuild;

internal sealed record PobQueueEntry(PobSource Source, PobBuild? Build, string? Error);

internal sealed class PobQueue
{
    private readonly List<PobQueueEntry> entries = [];
    internal IReadOnlyList<PobQueueEntry> Entries => entries;
    internal PobBuild? Main => entries.FirstOrDefault()?.Build;
    internal IReadOnlyList<PobBuild> Loaded { get; private set; } = [];

    internal void Restore(IEnumerable<PobSource> sources, GemCatalog catalog)
    {
        entries.Clear();
        foreach (var saved in sources)
        {
            var source = saved ?? new PobSource("");
            try
            {
                var build = PobImport.Parse(source, catalog);
                entries.Add(new(build.Source, build, null));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or XmlException or ArgumentException)
            {
                entries.Add(new(source, null, ex.Message));
            }
        }
        RefreshLoaded();
    }

    internal void Append(PobBuild build)
    {
        entries.Add(new(build.Source, build, null));
        RefreshLoaded();
    }

    internal void RemoveAt(int index)
    {
        entries.RemoveAt(index);
        RefreshLoaded();
    }

    internal void Swap(int first, int second)
    {
        (entries[first], entries[second]) = (entries[second], entries[first]);
        RefreshLoaded();
    }

    private void RefreshLoaded() => Loaded = entries.Select(entry => entry.Build).OfType<PobBuild>().ToArray();
}
