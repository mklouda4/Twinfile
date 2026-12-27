using System;
using Avalonia;
using Avalonia.Logging;
using Twinfile.App.Services;

namespace Twinfile.App;

internal static class Program
{
	private const string RestoreExplorer = "--restore-explorer";

	/// <summary>Volá odinstalátor. Náhradu Průzkumníka vypne jen tehdy, když vede na tuhle kopii.</summary>
	private const string Uninstall = "--uninstall";

	public static SingleInstance? Instance { get; private set; }

	public static string? StartPath { get; private set; }

	[STAThread]
	public static void Main(string[] args)
	{
		if (args.Length == 1 && args[0] == RestoreExplorer)
		{
			ExplorerReplacement.ForCurrentApp()?.Disable();
			ExplorerReplacement.NotifyShell();
			return;
		}
		if (args.Length == 1 && args[0] == Uninstall)
		{
			if (ExplorerReplacement.ForCurrentApp() is { PointsHere: true } explorer)
			{
				explorer.Disable();
				ExplorerReplacement.NotifyShell();
			}
			return;
		}
		StartPath = Services.StartPath.Parse(args);
		string name = SingleInstance.DefaultName;
		using SingleInstance? instance = SingleInstance.TryAcquire(name);
		if (instance == null && SingleInstance.Send(name, StartPath, TimeSpan.FromSeconds(5)))
		{
			return;
		}
		Instance = instance;
		BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
	}

	public static AppBuilder BuildAvaloniaApp()
	{
		return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
			.LogToTrace(LogEventLevel.Warning);
	}
}
