using Twinfile.App.Services;

namespace Twinfile.App.Tests;

public sealed class ShellMenuTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("Twinfile-").FullName;

	public void Dispose() => TestCleanup.Delete(_folder);

	[Theory]
	[InlineData("Open wit&h", "Open wit_h")]
	[InlineData("Přidat do a_b.zip", "Přidat do a__b.zip")]
	[InlineData("Najít && nahradit", "Najít & nahradit")]
	[InlineData("&Kopírovat\tCtrl+C", "_Kopírovat")]
	public void Label_uses_avalonia_access_keys(string text, string expected) => Assert.Equal(expected, Item(text).Header);

	[Fact]
	public void Own_commands_and_leftover_separators_are_left_out()
	{
		ShellMenuItem[] items = [Item("Otevřít", "open"), Item(""), Item("7-Zip"), Item(""), Item("Kopírovat", "Copy"), Item(""), Item("Odeslat"), Item(""), Item("Vlastnosti", "properties")];
		Assert.Equal(["7-Zip", "", "Odeslat"], ShellMenuItem.WithoutOwn(items).Select(i => i.Text));
	}

	[Fact]
	public async Task Menu_of_a_file_can_be_read()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		string file = Path.Combine(_folder, "a.txt");
		File.WriteAllText(file, "");
		Assert.Contains(await WindowsShell.ReadMenuAsync([file]), i => i.Verb == "properties");
	}

	private static ShellMenuItem Item(string text, string verb = "") => new(text, verb, true, false, null, []);
}
