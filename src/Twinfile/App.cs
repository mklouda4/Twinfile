using Avalonia.Markup.Xaml;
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
using Avalonia.Themes.Fluent;
using Twinfile.App.Services;
using Twinfile.App.Views;
using Twinfile.Core.Storage;

namespace Twinfile.App;

public partial class App : Application
{
	public override void Initialize()
	{
		AvaloniaXamlLoader.Load(this);
	}

	public override void OnFrameworkInitializationCompleted()
	{
		if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime classicDesktopStyleApplicationLifetime)
		{
			JsonStore.ImportFrom(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(JsonStore.DataDirectory), "MjFiles"), JsonStore.DataDirectory);
			AppState state = new AppState(JsonStore.DataDirectory);
			AppState state2 = state;
			string[] args = classicDesktopStyleApplicationLifetime.Args;
			object startPath;
			if (args != null && args.Length >= 1)
			{
				string text = args[0];
				startPath = text;
			}
			else
			{
				startPath = null;
			}
			classicDesktopStyleApplicationLifetime.MainWindow = new MainWindow(state2, (string?)startPath);
			classicDesktopStyleApplicationLifetime.Exit += (object? _, ControlledApplicationLifetimeExitEventArgs _) =>
			{
				state.CleanTemp();
			};
		}
		base.OnFrameworkInitializationCompleted();
	}
}
