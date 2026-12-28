using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Converters;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.Themes.Fluent;
using Twinfile.App.Services;
using Twinfile.App.Views;
using Twinfile.Core.Storage;

namespace Twinfile.App;

public partial class App : Application
{
	private WinEHotkey? _winE;

	private Action? _showFromHotkey;

	public override void Initialize()
	{
		AvaloniaXamlLoader.Load(this);
	}

	public override void OnFrameworkInitializationCompleted()
	{
		if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime classicDesktopStyleApplicationLifetime)
		{
			JsonStore.ImportFrom(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(JsonStore.DataDirectory)!, "MjFiles"), JsonStore.DataDirectory);
			AppState state = new AppState(JsonStore.DataDirectory);
			MainWindow window = new MainWindow(state, Program.StartPath);
			classicDesktopStyleApplicationLifetime.MainWindow = window;
			window.Opened += (object? _, EventArgs _) =>
			{
				Program.Instance?.Listen((string? path) => Dispatcher.UIThread.Post(() => window.OpenFromOutside(path)));
			};
			if (JsonStore.CustomDirectory == null)
			{
				RepairExplorerReplacement();
				_showFromHotkey = () => Dispatcher.UIThread.Post(() => window.OpenFromOutside(null));
				UpdateWinE();
			}
			classicDesktopStyleApplicationLifetime.Exit += (object? _, ControlledApplicationLifetimeExitEventArgs _) =>
			{
				_winE?.Dispose();
				state.CleanTemp();
			};
		}
		base.OnFrameworkInitializationCompleted();
	}

	/// <summary>Zapne nebo vypne zachytávání Win+E podle toho, jestli Twinfile nahrazuje Průzkumníka.</summary>
	public void UpdateWinE()
	{
		bool wanted = false;
		try
		{
			wanted = _showFromHotkey != null && ExplorerReplacement.ForCurrentApp() is { IsEnabled: true, PointsHere: true };
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
		{
			// Bez přístupu k registru zůstane Win+E Průzkumníkovi.
		}
		if (!wanted)
		{
			_winE?.Dispose();
			_winE = null;
		}
		else
		{
			_winE ??= WinEHotkey.Start(_showFromHotkey!);
		}
	}

	private static void RepairExplorerReplacement()
	{
		try
		{
			if (ExplorerReplacement.ForCurrentApp()?.Repair() == true)
			{
				ExplorerReplacement.NotifyShell();
			}
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
		{
			// Aplikace má naběhnout i se zamčeným registrem.
		}
	}
}
