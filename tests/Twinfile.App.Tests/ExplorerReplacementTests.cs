using Twinfile.App.Services;

namespace Twinfile.App.Tests;

public sealed class ExplorerReplacementTests
{
	private const string Exe = @"D:\Apps\Twinfile\Twinfile.exe";
	private const string Folders = @"Software\Classes\Directory\shell";
	private const string Drives = @"Software\Classes\Drive\shell";
	private const string WinE = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command";

	private sealed class Memory : IRegistryValues
	{
		public readonly SortedDictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);

		private static string Id(string key, string name) => key + "|" + name;

		public string? Read(string key, string name) => Values.GetValueOrDefault(Id(key, name));

		public void Write(string key, string name, string value) => Values[Id(key, name)] = value;

		public void Remove(string key, string name) => Values.Remove(Id(key, name));

		public void RemoveKey(string key)
		{
			foreach (string id in Values.Keys.Where(k => k.StartsWith(key + "|", StringComparison.OrdinalIgnoreCase) || k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
			{
				Values.Remove(id);
			}
		}
	}

	[Fact]
	public void Enable_registers_folders_drives_and_win_e()
	{
		Memory registry = new();
		ExplorerReplacement explorer = new(registry, Exe);
		explorer.Enable();
		Assert.True(explorer.IsEnabled);
		foreach (string shell in new[] { Folders, Drives })
		{
			Assert.Equal("twinfile", registry.Read(shell, ""));
			Assert.Equal($"\"{Exe}\" \"%1\"", registry.Read(shell + @"\twinfile\command", ""));
		}
		Assert.Equal($"\"{Exe}\"", registry.Read(WinE, ""));
		Assert.Equal("", registry.Read(WinE, "DelegateExecute"));
	}

	[Fact]
	public void Disable_leaves_clean_registry()
	{
		Memory registry = new();
		ExplorerReplacement explorer = new(registry, Exe);
		explorer.Enable();
		explorer.Enable();
		explorer.Disable();
		Assert.False(explorer.IsEnabled);
		Assert.Empty(registry.Values);
	}

	[Fact]
	public void Disable_restores_previous_manager()
	{
		Memory registry = new();
		registry.Write(Folders, "", "totalcmd");
		registry.Write(Folders + @"\totalcmd\command", "", "TOTALCMD64.EXE");
		registry.Write(WinE, "", "TOTALCMD64.EXE");
		Dictionary<string, string> before = new(registry.Values);
		ExplorerReplacement explorer = new(registry, Exe);
		explorer.Enable();
		explorer.Enable();
		explorer.Disable();
		Assert.Equal(before.OrderBy(p => p.Key), registry.Values.OrderBy(p => p.Key));
	}

	[Fact]
	public void Disable_keeps_manager_that_took_over_later()
	{
		Memory registry = new();
		ExplorerReplacement explorer = new(registry, Exe);
		explorer.Enable();
		registry.Write(Folders, "", "files");
		registry.Write(WinE, "", "files.exe");
		explorer.Disable();
		Assert.Equal("files", registry.Read(Folders, ""));
		Assert.Equal("files.exe", registry.Read(WinE, ""));
		Assert.Null(registry.Read(Drives, ""));
	}

	[Fact]
	public void Repair_only_after_old_program_is_gone()
	{
		Memory registry = new();
		new ExplorerReplacement(registry, Exe).Enable();
		const string moved = @"E:\Twinfile\Twinfile.exe";
		Assert.False(new ExplorerReplacement(registry, moved, _ => true).Repair());
		ExplorerReplacement explorer = new(registry, moved, _ => false);
		Assert.True(explorer.Repair());
		Assert.Contains(moved, registry.Read(Drives + @"\twinfile\command", ""));
		Assert.Contains(moved, registry.Read(WinE, ""));
		explorer.Disable();
		Assert.Empty(registry.Values);
	}

	[Fact]
	public void Points_here_only_for_registered_copy()
	{
		Memory registry = new();
		ExplorerReplacement explorer = new(registry, Exe);
		Assert.False(explorer.PointsHere);
		explorer.Enable();
		Assert.True(explorer.PointsHere);
		Assert.False(new ExplorerReplacement(registry, @"E:\Portable\Twinfile.exe").PointsHere);
		// I když výchozí program převzal jiný správce, položka v nabídce po odinstalaci zůstat nesmí.
		registry.Write(Folders, "", "files");
		Assert.True(explorer.PointsHere);
	}

	[Fact]
	public void Repair_does_nothing_when_disabled()
	{
		Memory registry = new();
		Assert.False(new ExplorerReplacement(registry, Exe, _ => false).Repair());
		Assert.Empty(registry.Values);
	}
}
