namespace RbgCanInsight.Analysis.Projects;

/// <summary>Reads a one-based COM automation collection item by item, counting what cannot be read so that the
/// caller can tell the user instead of silently returning a shorter list. Has no dependency on COM itself.</summary>
public sealed class ComCollectionReader
{
    /// <summary>Items skipped so far, over every collection read with this instance.</summary>
    public int Skipped { get; private set; }

    public IEnumerable<object> Items(int count, Func<int, object?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        for (var index = 1; index <= count; index++)
        {
            object? item = null;
            try { item = read(index); }
            catch (Exception) { /* counted below: any COM failure makes this one item unreadable */ }
            if (item is null) Skipped++;
            else yield return item;
        }
    }

    /// <summary>Records an item that was returned but lacks what is needed to use it (no file path).</summary>
    public void Skip() => Skipped++;

    public string Describe(int databases, int diagnostics, int offlineSources) =>
        $"Read {databases} database(s), {diagnostics} diagnostic description(s), and {offlineSources} offline source(s) via read-only COM." +
        (Skipped > 0 ? $" {Skipped} item(s) could not be read and were skipped." : string.Empty);
}
