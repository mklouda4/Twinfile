using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.App.Views;
using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Location = Twinfile.Core.FileSystems.Location;

namespace Twinfile.App.Tests;

public sealed class CompareWindowTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("Twinfile-").FullName;

	public void Dispose() => TestCleanup.Delete(_folder);

	public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());

	private Location Side(string name) => new(LocalFileSystem.Instance, Directory.CreateDirectory(Path.Combine(_folder, name)).FullName);

	[Fact]
	public async Task Old_plan_cannot_be_run_while_comparing_again()
	{
		using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(CompareWindowTests));
		await session.Dispatch(async () =>
		{
			Location left = Side("a");
			Location right = Side("b");
			File.WriteAllText(Path.Combine(left.Path, "nový.txt"), "x");
			CompareWindow window = new(new AppState(Path.Combine(_folder, "nastavení")), new JobList(), left, right, new HashSet<string>());
			Button run = window.FindControl<Button>("RunButton")!;
			CheckBox same = window.FindControl<CheckBox>("ShowSame")!;
			await window.CompareAsync();
			Assert.True(run.IsEnabled);

			// Porovnání se dokončí až na tomhle vlákně, takže do await určitě běží.
			Task comparing = window.CompareAsync();
			same.IsChecked = true;
			Assert.False(run.IsEnabled);
			window.List.SetAction(SyncAction.DeleteLeft);
			Assert.False(run.IsEnabled);

			await comparing;
			Assert.True(run.IsEnabled);
			window.List.SetAction(SyncAction.None);
			Assert.False(run.IsEnabled);
			return true;
		}, CancellationToken.None);
	}
}
