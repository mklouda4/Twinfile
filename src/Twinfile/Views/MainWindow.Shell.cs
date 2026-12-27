using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Twinfile.App.Services;
using Twinfile.Core.Localization;

namespace Twinfile.App.Views;

/// <summary>Menu Windows jako podnabídka. Čte se, až když na ni uživatel najede, aby nezdržovalo pravý klik.</summary>
public partial class MainWindow
{
	private MenuItem WindowsSubmenu(IReadOnlyList<string> paths)
	{
		MenuItem loading = new MenuItem { Header = L.T("Načítám…"), IsEnabled = false };
		// Položky, které si programy kreslí samy, jsou jen v původním menu.
		MenuItem original = new MenuItem { Header = L.T("Menu Windows…") };
		original.Click += (_, _) => Dispatcher.UIThread.Post(() => ShowWindowsMenu(extended: false), DispatcherPriority.Background);
		MenuItem submenu = new MenuItem { Header = "Windows", Items = { loading, new Separator(), original } };
		bool started = false;
		submenu.SubmenuOpened += async (_, _) =>
		{
			// Událost sem probublá i z vnořených podnabídek.
			if (started)
			{
				return;
			}
			started = true;
			try
			{
				IReadOnlyList<ShellMenuItem> items = ShellMenuItem.WithoutOwn(await WindowsShell.ReadMenuAsync(paths));
				submenu.Items.Remove(loading);
				List<Control> controls = ShellItems(items, paths, []);
				for (int i = 0; i < controls.Count; i++)
				{
					submenu.Items.Insert(i, controls[i]);
				}
			}
			catch (Exception ex)
			{
				loading.Header = ex.Message.Replace("_", "__");
			}
		};
		return submenu;
	}

	private List<Control> ShellItems(IReadOnlyList<ShellMenuItem> items, IReadOnlyList<string> paths, IReadOnlyList<(string Text, int Order)> parents)
	{
		List<Control> controls = new List<Control>();
		for (int i = 0; i < items.Count; i++)
		{
			ShellMenuItem item = items[i];
			if (item.IsSeparator)
			{
				controls.Add(new Separator());
				continue;
			}
			List<(string Text, int Order)> path = [.. parents, (item.Text, items.Take(i).Count(other => other.Text == item.Text))];
			MenuItem control = new MenuItem
			{
				Header = item.Header,
				IsEnabled = item.IsEnabled,
				Icon = item.Icon == null ? null : new Image { Source = item.Icon.ToBitmap(), Width = 16.0, Height = 16.0 },
				ToggleType = item.IsChecked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None,
				IsChecked = item.IsChecked
			};
			if (item.Children.Count > 0)
			{
				control.ItemsSource = ShellItems(item.Children, paths, path);
			}
			else
			{
				// Nejdřív se zavře nabídka, program si pak může otevřít vlastní okno.
				control.Click += (_, _) => Dispatcher.UIThread.Post(async () => await GuardAsync(() =>
				{
					WindowsShell.InvokeMenu(this, paths, path);
					return Task.CompletedTask;
				}), DispatcherPriority.Background);
			}
			controls.Add(control);
		}
		return controls;
	}
}
