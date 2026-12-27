using System.Text;
using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Viewing;

namespace Twinfile.Core.Tests;

public sealed class CompareAndViewTests : IDisposable
{
    private readonly TestFolder _t = new();

    public void Dispose() => _t.Dispose();

    [Theory]
    [InlineData("a b c d e", "a x c e f", " a|~b/x| c|-d| e|+f")]
    [InlineData("a b", "a b", " a| b")]
    [InlineData("a b", "c d", "~a/c|~b/d")]
    [InlineData("a a b", "a b b", " a|~a/b| b")]
    public void Rows_show_what_changed(string a, string b, string expected)
    {
        IReadOnlyList<DiffRow> rows = TextDiff.Compare(a.Split(' '), b.Split(' '));
        Assert.Equal(expected, string.Join('|', rows.Select(r => r.Kind switch
        {
            DiffKind.Same => " " + r.Left,
            DiffKind.LeftOnly => "-" + r.Left,
            DiffKind.RightOnly => "+" + r.Right,
            _ => "~" + r.Left + "/" + r.Right
        })));
    }

    [Fact]
    public void Random_texts_can_be_put_back_together_from_the_rows()
    {
        Random random = new(5);
        for (int round = 0; round < 300; round++)
        {
            string[] a = Lines(), b = Lines();
            IReadOnlyList<DiffRow> rows = TextDiff.Compare(a, b);
            Assert.Equal(a, rows.Where(r => r.LeftNumber != null).Select(r => r.Left));
            Assert.Equal(b, rows.Where(r => r.RightNumber != null).Select(r => r.Right));
            Assert.Equal(Enumerable.Range(1, a.Length), rows.Where(r => r.LeftNumber != null).Select(r => r.LeftNumber!.Value));
            Assert.All(rows.Where(r => r.Kind == DiffKind.Same), r => Assert.Equal(r.Left, r.Right));
            Assert.Equal(CommonLength(a, b), rows.Count(r => r.Kind == DiffKind.Same));
        }

        string[] Lines() => [.. Enumerable.Range(0, random.Next(0, 25)).Select(_ => ((char)('a' + random.Next(4))).ToString())];
    }

    /// <summary>Délka nejdelší společné posloupnosti, tedy nejvíc řádků, které jde označit za stejné.</summary>
    private static int CommonLength(string[] a, string[] b)
    {
        int[,] length = new int[a.Length + 1, b.Length + 1];
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                length[i, j] = a[i - 1] == b[j - 1] ? length[i - 1, j - 1] + 1 : Math.Max(length[i - 1, j], length[i, j - 1]);
            }
        }
        return length[a.Length, b.Length];
    }

    [Fact]
    public void Whitespace_can_be_ignored()
    {
        Assert.Equal(DiffKind.Same, Assert.Single(TextDiff.Compare(["a  b"], [" ab "], ignoreWhitespace: true)).Kind);
        Assert.Equal(DiffKind.Changed, Assert.Single(TextDiff.Compare(["a  b"], [" ab "])).Kind);
    }

    public static TheoryData<string> Encodings => ["utf-8", "utf-8 bom", "windows-1250", "utf-16", "utf-16BE"];

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Large_file_is_read_by_lines_in_any_encoding(string name)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = name == "utf-8" ? new UTF8Encoding(false) : Encoding.GetEncoding(name.Split(' ')[0]);
        string[] lines = [.. Enumerable.Range(0, 9000).Select(i => $"řádek {i} žluťoučký kůň" + new string('.', i % 90))];
        lines[7000] += " JEHLA Ž";
        string path = Path.Combine(_t.Root, "text.txt");
        File.WriteAllText(path, string.Join("\r\n", lines), encoding);

        using LargeFile file = new(path);
        Assert.False(name.StartsWith("utf-16") ? false : file.LooksBinary);
        IReadOnlyList<ViewLine> read = file.ReadLines(0, 20000);
        Assert.Equal(lines, read.Select(l => l.Text));
        Assert.Equal(file.Length, read[^1].End);

        ViewLine line = read[5000];
        Assert.Equal(line.Offset, file.AlignToLine(line.Offset + 6));
        Assert.Equal(read[4990].Offset, file.MoveUp(line.Offset, 10));
        Assert.Equal(read[5010].Offset, file.MoveDown(line.Offset, 10));

        long found = file.Find("jehla ž", 0, matchCase: false)!.Value;
        Assert.Equal(read[7000].Offset, file.AlignToLine(found));
        Assert.Equal(found, file.Find("JEHLA Ž", 0, matchCase: true));
        Assert.Null(file.Find("jehla ž", 0, matchCase: true));
        Assert.Null(file.Find("JEHLA Ž", found + 2, matchCase: true));
    }

    [Fact]
    public void Long_line_is_split_without_breaking_a_character()
    {
        string path = Path.Combine(_t.Root, "radek.txt");
        string text = "x" + string.Concat(Enumerable.Repeat("ž", 9000));
        File.WriteAllText(path, text);
        using LargeFile file = new(path);
        IReadOnlyList<ViewLine> read = file.ReadLines(0, 100);
        Assert.Equal(text, string.Concat(read.Select(l => l.Text)));
        Assert.All(read, l => Assert.True(l.End - l.Offset <= LargeFile.MaxLineBytes));
        Assert.Equal(read[2].Offset, file.AlignToLine(read[2].Offset + 100));
    }

    [Fact]
    public void Bytes_are_shown_in_hex_and_text()
    {
        Assert.Equal("000000001F  41 00 7E 7F                                       A.~.", LargeFile.HexRow(31, [0x41, 0, 0x7E, 0x7F]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Folders_are_compared(bool byContent)
    {
        DateTime later = TestFolder.Time.AddHours(1);
        Write("L/stejny.txt", "abc", TestFolder.Time);
        Write("R/stejny.txt", "abc", TestFolder.Time);
        Write("L/jen vlevo.txt", "1", TestFolder.Time);
        Write("R/pod/jen vpravo.txt", "1", TestFolder.Time);
        Write("L/pod/novejsi.txt", "12", later);
        Write("R/pod/novejsi.txt", "1", TestFolder.Time);
        Write("L/obsah.txt", "abc", TestFolder.Time);
        Write("R/obsah.txt", "abd", TestFolder.Time);
        Write("L/druh", "soubor", TestFolder.Time);
        Directory.CreateDirectory(_t["R/druh"]);

        CompareOptions options = new() { ByContent = byContent };
        IReadOnlyList<CompareItem> result = await Compare(options);
        Assert.Equal(new Dictionary<string, CompareState>
        {
            ["druh"] = CompareState.Error,
            ["jen vlevo.txt"] = CompareState.LeftOnly,
            ["obsah.txt"] = byContent ? CompareState.Different : CompareState.Same,
            ["pod/jen vpravo.txt"] = CompareState.RightOnly,
            ["pod/novejsi.txt"] = CompareState.LeftNewer,
            ["stejny.txt"] = CompareState.Same
        }, result.OrderBy(i => i.RelativePath, StringComparer.Ordinal).ToDictionary(i => i.RelativePath, i => i.State));

        Assert.Equal(["jen vlevo.txt", "stejny.txt"], (await Compare(options with { Only = new HashSet<string> { "stejny.txt", "jen vlevo.txt" } })).Select(i => i.RelativePath).Order());
        Assert.Equal(["pod/jen vpravo.txt", "pod/novejsi.txt"], (await Compare(options with { Only = new HashSet<string> { "pod" } })).Select(i => i.RelativePath).Order());

        Task<IReadOnlyList<CompareItem>> Compare(CompareOptions o) => FolderComparer.CompareAsync(new Location(LocalFileSystem.Instance, _t["L"]), new Location(LocalFileSystem.Instance, _t["R"]), o);
    }

    [Theory]
    [InlineData("abc", "abc", null)]
    [InlineData("abc", "abX", 2L)]
    [InlineData("abc", "ab", 2L)]
    [InlineData("", "a", 0L)]
    public async Task First_difference_is_found(string a, string b, long? expected)
    {
        string start = new('=', 600_000);
        foreach (string prefix in new[] { "", start })
        {
            Write("a.bin", prefix + a, TestFolder.Time);
            Write("b.bin", prefix + b, TestFolder.Time);
            LocalFileSystem fs = LocalFileSystem.Instance;
            long? found = await FolderComparer.FirstDifferenceAsync(fs, (await fs.FindAsync(_t["a.bin"]))!, fs, (await fs.FindAsync(_t["b.bin"]))!, CancellationToken.None);
            Assert.Equal(expected + prefix.Length, found);
        }
    }

    private void Write(string name, string content, DateTime time)
    {
        string path = _t[name];
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, time);
    }

    [Fact]
    public async Task Linked_folders_and_hidden_files_are_not_left_out_silently()
    {
        Write("L/odkaz/a.txt", "1", TestFolder.Time);
        Write("cil/b.txt", "1", TestFolder.Time);
        _t.MakeDirectory("R");
        _t.Link("R/odkaz", "cil");
        Write("L/f.txt", "1", TestFolder.Time);
        Write(OperatingSystem.IsWindows() ? "R/f.txt" : "R/.x", "22", TestFolder.Time);
        Write("R/.skryty", "1", TestFolder.Time);
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(_t["R/f.txt"], FileAttributes.Hidden);
            File.SetAttributes(_t["R/.skryty"], FileAttributes.Hidden);
        }

        IReadOnlyList<CompareItem> result = await FolderComparer.CompareAsync(_t.At("L"), _t.At("R"), new CompareOptions { IncludeHidden = false });

        Assert.Equal(["f.txt", "odkaz"], result.Select(i => i.RelativePath).Order());
        CompareItem link = result.Single(i => i.Name == "odkaz");
        Assert.Equal(CompareState.Error, link.State);
        Assert.NotNull(link.Note);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(CompareState.Different, result.Single(i => i.Name == "f.txt").State);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("tajné heslo")]
    public void Stored_password_can_be_read_back(string password)
    {
        if (Twinfile.Core.Storage.Secrets.CanStore)
        {
            Assert.Equal(password, Twinfile.Core.Storage.Secrets.Unprotect(Twinfile.Core.Storage.Secrets.Protect(password)));
        }
    }
}
