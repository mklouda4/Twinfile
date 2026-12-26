using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Twinfile.App.Services;

namespace Twinfile.App.Tests;

public sealed class ShellDragTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("Twinfile-test-").FullName;

	private int _prepared;

	public void Dispose() => Directory.Delete(_folder, recursive: true);

	private DelayedFiles Files(params string[] ready) => new([Path.Combine(_folder, "žluť.txt"), Path.Combine(_folder, "druhý.txt")], () =>
	{
		_prepared++;
		foreach (string name in ready)
		{
			File.WriteAllText(Path.Combine(_folder, name), "x");
		}
		return Task.CompletedTask;
	});

	private static string[] Names(DelayedFiles files)
	{
		FORMATETC format = new() { cfFormat = 15, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
		files.GetData(ref format, out STGMEDIUM medium);
		try
		{
			byte[] data = new byte[2000];
			int length = Math.Min(data.Length, (int)GlobalSize(medium.unionmember));
			Marshal.Copy(medium.unionmember, data, 0, length);
			string text = Encoding.Unicode.GetString(data, data[0], length - data[0]);
			return [.. text[..text.IndexOf("\0\0", StringComparison.Ordinal)].Split('\0').Select(p => Path.GetFileName(p))];
		}
		finally
		{
			Marshal.FreeHGlobal(medium.unionmember);
		}
	}

	[Fact]
	public void Files_are_prepared_only_after_the_drop_and_once()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		DelayedFiles files = Files("žluť.txt", "druhý.txt");
		Assert.Equal(["žluť.txt", "druhý.txt"], Names(files));
		Assert.Equal(0, _prepared);
		Assert.True(files.IsUnused);

		files.Dropped = true;
		Assert.Equal(["žluť.txt", "druhý.txt"], Names(files));
		Assert.Equal(["žluť.txt", "druhý.txt"], Names(files));
		Assert.Equal(1, _prepared);
		Assert.False(files.IsUnused);
	}

	[Fact]
	public void Only_files_that_were_prepared_are_handed_over()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		DelayedFiles files = Files("druhý.txt");
		files.Dropped = true;
		Assert.Equal(["druhý.txt"], Names(files));

		DelayedFiles cancelled = new([Path.Combine(_folder, "x")], () => Task.FromCanceled(new CancellationToken(canceled: true))) { Dropped = true };
		Assert.Throws<COMException>(() => Names(cancelled));
	}

	[Fact]
	public void Names_from_a_server_cannot_point_to_other_files()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		string outside = Path.Combine(_folder, "cizí.txt");
		File.WriteAllText(outside, "x");
		string folder = Directory.CreateDirectory(Path.Combine(_folder, "temp")).FullName;

		IReadOnlyList<string> paths = ShellDrag.Paths(folder, [outside, @"..\cizí.txt", "../cizí.txt", "..", ".", "", "C:", @"\\server\x", "a.txt:proud", "a.txt.", "dobrý.txt"]);

		Assert.Equal([Path.Combine(folder, "dobrý.txt")], paths);
	}

	[DllImport("kernel32.dll")]
	private static extern nuint GlobalSize(nint memory);
}
