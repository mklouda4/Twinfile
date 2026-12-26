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
}
