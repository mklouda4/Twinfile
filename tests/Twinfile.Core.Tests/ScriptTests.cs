using System.Text;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

public sealed class ScriptTests
{
	private static async Task<(string Output, int Code)> RunAsync(ScriptLibrary library, ShellKind kind, string text, string directory, params string[] files)
	{
		Script script = library.Save(null, "", "můj skript & 'spol' %OS%", kind, text);
		List<string> lines = [];
		int code = await Shell.RunAsync(Shell.BuildScript(kind, script.Path, files, directory), (line, _) => { lock (lines) { lines.Add(line); } }, CancellationToken.None);
		return (string.Join("|", lines), code);
	}

	[Fact]
	public async Task Cmd_script_runs_in_the_folder_and_gets_names_unchanged()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		using TestFolder t = new();
		ScriptLibrary library = new(t["skripty"]);
		string directory = t.MakeDirectory("práce");
		// Bez uvozovek kolem %~1 by & rozdělilo příkaz už samo dávkové volání, proto v uvozovkách.
		const string text = "@echo off\necho žluť \"%~1\"\necho \"%~2\"\necho \"%CD%\"\nexit /b 3";
		Assert.Equal(($"žluť \"%OS% & echo podvrh\"|\"!x! ^ (a)\"|\"{directory}\"", 3), await RunAsync(library, ShellKind.Cmd, text, directory, "%OS% & echo podvrh", "!x! ^ (a)"));
		Assert.Equal(("[]", 0), await RunAsync(library, ShellKind.Cmd, "@echo [%~1]", directory));
	}

	[Fact]
	public async Task PowerShell_script_runs_in_the_folder_and_gets_names_unchanged()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		using TestFolder t = new();
		ScriptLibrary library = new(t["skripty"]);
		string directory = t.MakeDirectory("práce");
		const string text = "'žluť'\n$args\n(Get-Location).Path\nexit 3";
		string[] files = ["a'; 'podvrh", "b\u2019; $x; \u2018 %OS%", "-c"];
		Assert.Equal(($"žluť|{string.Join("|", files)}|{directory}", 3), await RunAsync(library, ShellKind.PowerShell, text, directory, files));
		Assert.Equal(("0", 0), await RunAsync(library, ShellKind.PowerShell, "$args.Count", directory));
	}

	[Theory]
	[InlineData(ShellKind.Cmd, "@echo %~nx1", 75, 82)]
	[InlineData(ShellKind.PowerShell, "Split-Path $args[0] -Leaf", 300, 330)]
	public async Task Script_never_runs_without_the_selected_files(ShellKind kind, string text, int fits, int tooMany)
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		using TestFolder t = new();
		ScriptLibrary library = new(t["skripty"]);
		// Soubory být nemusí, jde jen o délku cest. Každá má i s uvozovkami a mezerou 102 znaků.
		string[] files = Enumerable.Range(0, tooMany).Select(i => $@"C:\{i:000}".PadRight(99, 'x')).ToArray();
		Assert.Equal((Path.GetFileName(files[0]), 0), await RunAsync(library, kind, text, t.Root, files[..fits]));
		// Z delšího příkazu by cmd soubory mlčky vynechal a skript by běžel bez nich.
		await Assert.ThrowsAsync<IOException>(() => RunAsync(library, kind, text, t.Root, files));
	}

	[Fact]
	public async Task Bash_script_gets_names_unchanged()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}
		using TestFolder t = new();
		Assert.Equal(("$(x)|a b", 3), await RunAsync(new ScriptLibrary(t["skripty"]), ShellKind.Bash, "printf '%s\\n' \"$@\"\nexit 3", t.Root, "$(x)", "a b"));
	}

	[Fact]
	public void Sections_are_folders_and_the_type_is_the_extension()
	{
		using TestFolder t = new();
		ScriptLibrary library = new(t["skripty"]);
		Assert.Empty(library.All());
		ShellKind kind = Shell.Available[0];
		Script script = library.Save(null, " Git / Větve ", "úklid", kind, "první");
		Script pwsh = library.Save(null, "", "nový", ShellKind.Pwsh, "x");
		t.Write("skripty/poznámka.txt", "");
		Assert.Equal([pwsh, script], library.All());
		Assert.Equal(("Git/Větve", "úklid", kind), (script.Section, script.Name, script.Kind));

		Script moved = library.Save(script, "", "jiný", ShellKind.Pwsh, "druhý\nřádek");
		Assert.Equal("druhý" + Environment.NewLine + "řádek", ScriptLibrary.ReadText(moved));
		Assert.False(Directory.Exists(t["skripty/Git"]));
		Assert.Equal(["jiný.pwsh.ps1", "nový.pwsh.ps1", "poznámka.txt"], t.Tree("skripty"));
	}

	[Fact]
	public void Any_name_can_be_saved_and_never_replaces_another_script()
	{
		using TestFolder t = new();
		ScriptLibrary library = new(t["skripty"]);
		ShellKind kind = Shell.Available[0];
		Script first = library.Save(null, "..", "", kind, "a");
		Script second = library.Save(null, "", "../Skript", kind, "b");
		Script third = library.Save(null, "", "Skript", kind, "c");
		Assert.Equal("a", ScriptLibrary.ReadText(first));
		Assert.Equal("Skript (2)", third.Name);
		Assert.Equal(3, library.All().Count);
		Assert.Equal(["skripty"], Directory.GetFileSystemEntries(t.Root).Select(p => Path.GetFileName(p)));
		// Uložení beze změny názvu nesmí přidat další kopii.
		Assert.Equal(second, library.Save(second, second.Section, second.Name, kind, "d"));
	}

	[Fact]
	public void Older_encoding_is_read_correctly()
	{
		using TestFolder t = new();
		ScriptLibrary library = new(t["skripty"]);
		Script script = library.Save(null, "", "starý", ShellKind.Pwsh, "x");
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		File.WriteAllBytes(script.Path, Encoding.GetEncoding(1250).GetBytes("echo žluť"));
		Assert.Equal("echo žluť", ScriptLibrary.ReadText(script));
	}
}
