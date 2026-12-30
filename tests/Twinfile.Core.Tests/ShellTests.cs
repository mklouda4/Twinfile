using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

public sealed class ShellTests
{
	[Theory]
	[InlineData("/tmp/a\u0003touch x\r")]
	[InlineData("/tmp/a\nb")]
	[InlineData("/tmp/a\u0015b")]
	[InlineData("/tmp/a\u001bb")]
	[InlineData("/tmp/a\u007fb")]
	public void Control_characters_never_reach_the_terminal(string directory)
	{
		foreach (ShellKind kind in Enum.GetValues<ShellKind>())
		{
			Assert.Throws<IOException>(() => Shell.ChangeDirectoryCommand(kind, directory));
		}
	}

	[Theory]
	[InlineData("/home/žofie/Moje složka-1.2_x+y@z", true)]
	[InlineData("/tmp/a'b", false)]
	[InlineData("/tmp/a\\b", false)]
	[InlineData("/tmp/a!b", false)]
	[InlineData("/tmp/a&b", false)]
	[InlineData("/tmp/a%b", false)]
	[InlineData("/tmp/a\nb", false)]
	public void Only_plain_names_are_typed_on_a_server(string directory, bool safe)
	{
		Assert.Equal(safe, Shell.IsSafeOnServer(directory));
	}

	[Fact]
	public async Task Program_planted_in_the_folder_is_not_used_as_the_shell()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		using TestFolder t = new();
		foreach (string name in new[] { "cmd.exe", "cmd.bat", "chcp.com", "chcp.bat", "powershell.exe" })
		{
			t.Write(name, "@echo podvrh");
		}
		foreach (ShellKind kind in new[] { ShellKind.Cmd, ShellKind.PowerShell })
		{
			List<string> lines = [];
			int code = await Shell.RunAsync(Shell.Build(kind, "echo žluť", t.Root), (text, _) => { lock (lines) { lines.Add(text); } }, CancellationToken.None);
			Assert.Equal(("žluť", 0), (string.Join(";", lines), code));
		}
		foreach (ShellKind kind in new[] { ShellKind.Cmd, ShellKind.PowerShell, ShellKind.Pwsh })
		{
			Assert.True(Path.IsPathFullyQualified(Shell.BuildWindow(kind, null, t.Root).FileName));
			Assert.True(Path.IsPathFullyQualified(Shell.Interactive(kind, t.Root).Program));
		}
	}

	[Fact]
	public async Task Network_folder_name_is_never_read_as_a_command()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		const string folder = @"\\127.0.0.1\neni%TWINFILE_COMMAND%&echo podvrh&";
		List<string> lines = [];
		int code = await Shell.RunAsync(Shell.Build(ShellKind.Cmd, "echo \"spuštěno\"", folder), (text, _) => { lock (lines) { lines.Add(text); } }, CancellationToken.None);
		// Do složky se nejde dostat, příkaz proto nesmí běžet jinde.
		Assert.NotEqual(0, code);
		Assert.DoesNotContain(lines, l => l.Contains("spuštěno") || l.Trim().Trim('"') == "podvrh");
		Assert.Throws<IOException>(() => Shell.BuildWindow(ShellKind.Cmd, "dir", folder));
		Assert.Throws<IOException>(() => Shell.Interactive(ShellKind.Cmd, folder));
		Assert.Throws<IOException>(() => Shell.ChangeDirectoryCommand(ShellKind.Cmd, folder));
	}

	[Fact]
	public async Task Command_runs_in_a_network_folder_with_a_percent_sign()
	{
		using TestFolder t = new();
		t.Write("a %OS% ž/soubor.txt", "");
		string folder = @"\\localhost\" + t["a %OS% ž"].Replace(":", "$");
		// Správcovské sdílení disku nemusí být dostupné.
		if (!OperatingSystem.IsWindows() || !Directory.Exists(folder))
		{
			return;
		}
		List<string> lines = [];
		int code = await Shell.RunAsync(Shell.Build(ShellKind.Cmd, "dir /b & exit /b 5", folder), (text, _) => { lock (lines) { lines.Add(text); } }, CancellationToken.None);
		Assert.Equal(("soubor.txt", 5), (string.Join(";", lines), code));
	}

	[Theory]
	[InlineData("a'; calc; '")]
	[InlineData("a\u2019; calc; \u2018")]
	[InlineData("a\u201A; calc; \u201B")]
	public async Task Name_stays_one_text_in_PowerShell(string name)
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		using TestFolder t = new();
		List<string> lines = [];
		await Shell.RunAsync(Shell.Build(ShellKind.PowerShell, "Write-Output " + Shell.Quote(ShellKind.PowerShell, name), t.Root), (text, _) => { lock (lines) { lines.Add(text); } }, CancellationToken.None);
		Assert.Equal([name], lines);
	}

	[Fact]
	public async Task Output_written_just_before_the_end_is_not_lost()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		// Čtení se na prvním řádku zdrží, takže program skončí dřív, než se dočte druhý. Na vytíženém počítači se to stává samo.
		List<string> lines = [];
		await Shell.RunAsync(Shell.Build(ShellKind.PowerShell, "'první'; Start-Sleep -Milliseconds 800; 'druhý'", Path.GetTempPath()), (text, _) =>
		{
			lock (lines)
			{
				lines.Add(text);
			}
			if (text == "první")
			{
				Thread.Sleep(1200);
			}
		}, CancellationToken.None);
		lock (lines)
		{
			Assert.Equal(["první", "druhý"], lines);
		}
	}

	[Fact]
	public async Task Stop_works_while_a_background_program_keeps_writing()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		using CancellationTokenSource stop = new();
		int count = 0;
		// Příkaz skončí hned, výstup dál plní program na pozadí. Zdržené čtení ho brzdí, takže do zastavení nestihne doběhnout.
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Shell.RunAsync(Shell.Build(ShellKind.Cmd, "start /b cmd /d /c \"for /l %i in (1,1,2000) do @echo %i\"", Path.GetTempPath()), (_, _) =>
		{
			if (Interlocked.Increment(ref count) == 50)
			{
				stop.Cancel();
			}
			if (!stop.IsCancellationRequested)
			{
				Thread.Sleep(5);
			}
		}, stop.Token));
	}

	[Fact]
	public void Quotes_and_substitutions_stay_literal()
	{
		Assert.Equal("cd -- '/tmp/a'\\''; $(x) `y`'", Shell.ChangeDirectoryCommand(ShellKind.Bash, "/tmp/a'; $(x) `y`"));
	}

	[Theory]
	[InlineData("echo žluť", "žluť")]
	[InlineData("echo \"a & b\" & echo c|findstr c", "\"a & b\" ;c")]
	[InlineData("echo 100% \"%OS%\" !x! ^& d", "100% \"Windows_NT\" !x! & d")]
	[InlineData("dir /b \"háček & spol\"", "ř.txt")]
	public async Task Cmd_keeps_diacritics_and_special_characters(string command, string expected)
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		using TestFolder t = new();
		t.Write("háček & spol/ř.txt", "");
		List<string> lines = [];
		int code = await Shell.RunAsync(Shell.Build(ShellKind.Cmd, command, t.Root), (text, _) => { lock (lines) { lines.Add(text); } }, CancellationToken.None);
		Assert.Equal((expected, 0), (string.Join(";", lines), code));
		Assert.Equal(5, await Shell.RunAsync(Shell.Build(ShellKind.Cmd, "exit /b 5", t.Root), (_, _) => { }, CancellationToken.None));
	}
}
