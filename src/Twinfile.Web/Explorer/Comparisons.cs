using System.Collections.Concurrent;
using System.Text;
using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.Web.Explorer;

public sealed record CompareRequest(string? Left, string? Right, bool Recursive, bool ByContent, bool IgnoreTime, bool Hidden, string[]? Only);

public sealed record CompareSide(long Size, DateTime Time);

public sealed record CompareEntry(string Path, bool Dir, CompareState State, CompareSide? Left, CompareSide? Right, string? Note);

public sealed record CompareResult(bool Running, string? Current, IEnumerable<CompareEntry>? Items);

public sealed record SyncRequest(Dictionary<int, SyncAction>? Actions, bool Permanent);

/// <summary>Obsah dvou textů, nebo u ostatních souborů místo prvního rozdílu.</summary>
public sealed record DiffResult(bool Text, IEnumerable<object?[]>? Rows, long? FirstDifference, long LeftSize, long RightSize);

/// <summary>
/// Porovnání složek. Výsledek zůstává na serveru a prohlížeč na položky odkazuje číslem, takže nemůže poslat
/// cestu, která v porovnání nebyla.
/// </summary>
public sealed class Comparisons(IHostApplicationLifetime lifetime)
{
    private const long TextLimit = 20 * 1024 * 1024;

    private static readonly TimeSpan KeepUnused = TimeSpan.FromHours(2);

    private readonly ConcurrentDictionary<int, Comparison> _all = new();

    private int _lastId;

    private sealed class Comparison(Location left, Location right, CancellationToken stopping) : IProgress<string>
    {
        public Location Left { get; } = left;

        public Location Right { get; } = right;

        public CancellationTokenSource Cancel { get; } = CancellationTokenSource.CreateLinkedTokenSource(stopping);

        public Task<IReadOnlyList<CompareItem>> Items { get; set; } = null!;

        public string? Current { get; private set; }

        public DateTime Used { get; set; } = DateTime.UtcNow;

        public void Report(string value) => Current = value;
    }

    public int Start(Location left, Location right, CompareOptions options)
    {
        if (left.FileSystem.Id == right.FileSystem.Id && left.FileSystem.NameComparer.Equals(left.Path, right.Path))
        {
            throw new ExplorerException(L.T("V obou panelech je stejná složka."));
        }
        foreach ((int old, Comparison unused) in _all)
        {
            if (unused.Used < DateTime.UtcNow - KeepUnused)
            {
                Close(old);
            }
        }
        int id = Interlocked.Increment(ref _lastId);
        Comparison comparison = new(left, right, lifetime.ApplicationStopping);
        comparison.Items = Task.Run(() => FolderComparer.CompareAsync(left, right, options, comparison, comparison.Cancel.Token));
        _all[id] = comparison;
        return id;
    }

    /// <summary>Chvíli počká, aby se rychlé porovnání vrátilo hned napoprvé.</summary>
    public async Task<CompareResult> GetAsync(int id, CancellationToken ct)
    {
        Comparison comparison = Find(id);
        await Task.WhenAny(comparison.Items, Task.Delay(300, ct));
        if (!comparison.Items.IsCompleted)
        {
            return new CompareResult(true, comparison.Current, null);
        }
        return new CompareResult(false, null, (await comparison.Items).Select(i => new CompareEntry(i.RelativePath, i.IsDirectory, i.State, Side(i.Left), Side(i.Right), i.Note)));

        static CompareSide? Side(FileEntry? entry) => entry == null ? null : new CompareSide(entry.Size, entry.ModifiedUtc);
    }

    public void Close(int id)
    {
        if (_all.TryRemove(id, out Comparison? comparison))
        {
            comparison.Cancel.Cancel();
        }
    }

    public async Task<int> RunAsync(int id, SyncRequest request, Jobs jobs)
    {
        Comparison comparison = Find(id);
        IReadOnlyList<CompareItem> items = await comparison.Items;
        List<(CompareItem Item, SyncAction Action)> plan = [];
        foreach ((int index, SyncAction action) in request.Actions ?? [])
        {
            if (index < 0 || index >= items.Count || !Enum.IsDefined(action))
            {
                throw new ExplorerException(L.T("Porovnání už neplatí, spusť ho znovu."));
            }
            bool fromLeft = action is SyncAction.CopyToRight or SyncAction.DeleteLeft;
            if (action != SyncAction.None && items[index].State != CompareState.Error && (fromLeft ? items[index].Left : items[index].Right) != null)
            {
                plan.Add((items[index], action));
            }
        }
        if (plan.Count == 0)
        {
            throw new ExplorerException(L.T("Není co provést"));
        }
        HashSet<SyncAction> permanent = [];
        foreach ((SyncAction delete, SyncAction copy, Location side) in new[]
        {
            (SyncAction.DeleteLeft, SyncAction.CopyToLeft, comparison.Left),
            (SyncAction.DeleteRight, SyncAction.CopyToRight, comparison.Right)
        })
        {
            if (plan.Any(p => p.Action == delete || p.Action == copy) && !side.FileSystem.CanWrite)
            {
                throw new ExplorerException(L.T("Do tohoto archivu zapisovat nejde."));
            }
            if (plan.Any(p => p.Action == delete) && !Places.HasRecycleBin(side))
            {
                permanent.Add(delete);
            }
        }
        if (permanent.Count > 0 && !request.Permanent)
        {
            throw new ExplorerException(L.T("Tady koš není, položky jde smazat jen natrvalo."));
        }
        return jobs.Start(L.T("Synchronizuji složky"), (progress, _, stop) => SyncRunner.RunAsync(comparison.Left, comparison.Right, plan, progress, stop, permanent), comparison.Left.FileSystem, comparison.Right.FileSystem);
    }

    public async Task<DiffResult> DiffAsync(int id, int index, bool ignoreSpace, CancellationToken ct)
    {
        Comparison comparison = Find(id);
        IReadOnlyList<CompareItem> items = await comparison.Items;
        if (index < 0 || index >= items.Count || items[index] is not { IsDirectory: false, Left: { } left, Right: { } right })
        {
            throw new ExplorerException(L.T("Porovnat jde jen soubor, který je na obou stranách."));
        }
        return await DiffAsync(comparison.Left.FileSystem, left, comparison.Right.FileSystem, right, ignoreSpace, ct);
    }

    public static async Task<DiffResult> DiffAsync(IFileSystem leftFs, FileEntry left, IFileSystem rightFs, FileEntry right, bool ignoreSpace, CancellationToken ct)
    {
        if (left.IsDirectory || right.IsDirectory)
        {
            throw new ExplorerException(L.T("Porovnat jde jen soubor, který je na obou stranách."));
        }
        if (await ReadTextAsync(leftFs, left, ct) is { } a && await ReadTextAsync(rightFs, right, ct) is { } b)
        {
            return await Task.Run(() => TextResult(a, b, ignoreSpace, left.Size, right.Size), ct);
        }
        return new DiffResult(false, null, await FolderComparer.FirstDifferenceAsync(leftFs, left, rightFs, right, ct), left.Size, right.Size);
    }

    public static async Task<DiffResult> DiffAsync(byte[] left, byte[] right, bool ignoreSpace, CancellationToken ct)
    {
        if (Decode(left) is { } a && Decode(right) is { } b)
        {
            return await Task.Run(() => TextResult(a, b, ignoreSpace, left.Length, right.Length), ct);
        }
        int same = left.AsSpan().CommonPrefixLength(right);
        return new DiffResult(false, null, same == left.Length && same == right.Length ? null : same, left.Length, right.Length);
    }

    private static DiffResult TextResult(string a, string b, bool ignoreSpace, long leftSize, long rightSize)
    {
        IReadOnlyList<DiffRow> rows = TextDiff.Compare(TextDiff.SplitLines(a), TextDiff.SplitLines(b), ignoreSpace);
        // Shodný řádek se posílá jen jednou.
        return new DiffResult(true, rows.Select(r => new object?[] { (int)r.Kind, r.LeftNumber, r.Left, r.RightNumber, r.Kind == DiffKind.Same && r.Left == r.Right ? null : r.Right }), null, leftSize, rightSize);
    }

    /// <summary>Text souboru, nebo null, když je moc velký nebo to text není.</summary>
    private static async Task<string?> ReadTextAsync(IFileSystem fs, FileEntry file, CancellationToken ct)
    {
        if (file.Size > TextLimit)
        {
            return null;
        }
        using MemoryStream memory = new();
        await using (Stream stream = await fs.OpenReadAsync(file.Path, ct))
        {
            byte[] buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                // Velikost zapsaná v archivu nemusí být pravda.
                if (memory.Length + read > TextLimit)
                {
                    return null;
                }
                memory.Write(buffer, 0, read);
            }
        }
        return Decode(memory.ToArray());
    }

    private static string? Decode(byte[] data)
    {
        if (data is [0xFF, 0xFE, ..])
        {
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        }
        if (data is [0xFE, 0xFF, ..])
        {
            return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        }
        if (data.AsSpan().Contains((byte)0))
        {
            return null;
        }
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1250).GetString(data);
        }
    }

    private Comparison Find(int id)
    {
        if (!_all.TryGetValue(id, out Comparison? comparison))
        {
            throw new ExplorerException(L.T("Porovnání už neplatí, spusť ho znovu."));
        }
        comparison.Used = DateTime.UtcNow;
        return comparison;
    }
}
