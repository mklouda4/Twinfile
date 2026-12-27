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
