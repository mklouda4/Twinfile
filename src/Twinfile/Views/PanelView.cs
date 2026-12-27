using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.MarkupExtensions.CompiledBindings;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;

namespace Twinfile.App.Views;

public partial class PanelView : UserControl
{
	private bool _settingFilter;

	private string _quick = "";

	private readonly DispatcherTimer _quickTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromSeconds(3L)
	};

	public FileList List { get; } = new FileList();

	public PanelVm Vm => (PanelVm)DataContext;

	public event Action<string>? CommandTyped;

	public event Action? PlaceChanged;

	public event Action<FileEntry>? EntryOpened;

	public event Action<Control>? PlacesRequested;

	public PanelView()
	{
		InitializeComponent();
		ListHost.Children.Add(List.WithScrollBar());
		List.Opened += (FileEntry e) =>
		{
			EntryOpened?.Invoke(e);
		};
		List.SortRequested += async (SortColumn c) =>
		{
			TabVm tab = Vm.Tab;
			if (tab != null)
			{
				await tab.SortByAsync(c);
			}
		};
		List.Typed += OnTyped;
		List.PointerPressed += (object? _, PointerPressedEventArgs _) =>
		{
			EndQuickSearch();
		};
		List.LostFocus += (object? _, FocusChangedEventArgs _) =>
		{
			EndQuickSearch();
		};
		_quickTimer.Tick += (object? _, EventArgs _) =>
		{
			EndQuickSearch();
		};
		DataContextChanged += (object? _, EventArgs _) =>
		{
			if (DataContext is PanelVm panelVm)
			{
				panelVm.PropertyChanged += (object? obj, PropertyChangedEventArgs e) =>
				{
					if (e.PropertyName == "Tab")
					{
						AttachTab();
					}
				};
				AttachTab();
			}
		};
		CrumbScroller.SizeChanged += (object? _, SizeChangedEventArgs _) =>
		{
			ShowCrumbsEnd();
		};
		PlacesButton.Click += (object? _, RoutedEventArgs _) =>
		{
			PlacesRequested?.Invoke(PlacesButton);
		};
		GitButton.Click += (object? _, RoutedEventArgs _) =>
		{
			GitRequested?.Invoke();
		};
	}

	/// <summary>Kliknutí na větev ve stavovém řádku.</summary>
	public event Action? GitRequested;

	public Control GitAnchor => GitButton;

	public void OpenPlaces()
	{
		PlacesRequested?.Invoke(PlacesButton);
	}

	public void FocusAddress()
	{
		Address.Text = Vm.Tab?.PathText;
		Crumbs.IsVisible = false;
		Address.IsVisible = true;
		Address.Focus();
		Address.SelectAll();
	}

	private void OnAddressLeft(object? sender, RoutedEventArgs e)
	{
		// Nabídka po kliknutí pravým tlačítkem si fokus vezme jen na chvíli.
		if (Address.ContextFlyout?.IsOpen == true)
		{
			return;
		}
		Address.IsVisible = false;
		Crumbs.IsVisible = true;
	}

	private void OnCrumbsPressed(object? sender, PointerPressedEventArgs e)
	{
		if (e.GetCurrentPoint(Crumbs).Properties.IsLeftButtonPressed)
		{
			e.Handled = true;
			Dispatcher.UIThread.Post(FocusAddress);
		}
	}

	private void ShowCrumbs()
	{
		CrumbItems.Children.Clear();
		IReadOnlyList<PathPart> parts = Vm.Tab?.Place.Parts ?? [];
		for (int i = 0; i < parts.Count; i++)
		{
			PathPart part = parts[i];
			if (i > 0 && !parts[i - 1].Text.EndsWith(part.Separator))
			{
				CrumbItems.Children.Add(new TextBlock { Text = part.Separator.ToString(), Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center });
			}
			string? next = (i + 1 < parts.Count) ? parts[i + 1].Text : null;
			Button crumb = new Button
			{
				Classes = { "flat", "crumb" },
				Content = new TextBlock { Text = part.Text },
				Cursor = new Cursor(StandardCursorType.Hand)
			};
			AutomationProperties.SetName(crumb, part.Text);
			crumb.Click += async (object? _, RoutedEventArgs _) =>
			{
				if (next == null)
				{
					FocusAddress();
				}
				else if (Vm.Tab is { } tab)
				{
					List.Focus();
					await tab.GoAsync(part.Place, next);
				}
			};
			CrumbItems.Children.Add(crumb);
		}
		ShowCrumbsEnd();
	}

	/// <summary>Když se cesta nevejde, je vidět její konec.</summary>
	private void ShowCrumbsEnd()
	{
		Dispatcher.UIThread.Post(() => CrumbScroller.Offset = new Vector(Math.Max(0.0, CrumbScroller.Extent.Width - CrumbScroller.Viewport.Width), 0.0), DispatcherPriority.Background);
	}

	private void AttachTab()
	{
		TabVm tab = List.Tab;
		if (tab != null)
		{
			tab.PropertyChanged -= OnTabChanged;
		}
		EndQuickSearch();
		List.Tab = Vm.Tab;
		TabVm tab2 = Vm.Tab;
		if (tab2 != null)
		{
			tab2.PropertyChanged += OnTabChanged;
		}
		SyncFilter();
		ShowCrumbs();
		PlaceChanged?.Invoke();
	}

	private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == "Filter")
		{
			SyncFilter();
		}
		string propertyName = e.PropertyName;
		if ((propertyName == "Error" || propertyName == "PathText") ? true : false)
		{
			Address.Text = Vm.Tab?.PathText;
		}
		if (e.PropertyName == "Place")
		{
			EndQuickSearch();
			ShowCrumbs();
			List.Scroll = 0.0;
			PlaceChanged?.Invoke();
		}
	}

	private void SyncFilter()
	{
		string text = Vm.Tab?.Filter ?? "";
		if (FilterBox.Text != text)
		{
			_settingFilter = true;
			FilterBox.Text = text;
			_settingFilter = false;
		}
		if ((text == "" && !FilterBox.IsFocused) || text != "")
		{
			FilterBar.IsVisible = text != "";
		}
	}

	private void OnTyped(string text)
	{
		switch (Vm.State.Settings.Typing)
		{
		case TypingMode.Filter:
			ShowFilter(FilterBox.Text + text);
			return;
		case TypingMode.CommandLine:
			if (CommandTyped != null)
			{
				CommandTyped(text);
				return;
			}
			break;
		}
		QuickSearch(_quick + text);
	}

	public void OpenFilter()
	{
		ShowFilter(FilterBox.Text ?? "");
	}

	private void QuickSearch(string text)
	{
		int? num = Find(text, List.CursorRow, 1, includeCurrent: true);
		if (num.HasValue)
		{
			int valueOrDefault = num.GetValueOrDefault();
			List.MoveTo(valueOrDefault);
			Show(text);
		}
		else
		{
			Show(_quick);
		}
		void Show(string value)
		{
			_quick = value;
			QuickText.Text = value;
			Border quickBar = QuickBar;
			bool isVisible = (List.QuickSearchActive = value != "");
			quickBar.IsVisible = isVisible;
			_quickTimer.Stop();
			if (value != "")
			{
				_quickTimer.Start();
			}
		}
	}

	private int? Find(string text, int from, int step, bool includeCurrent)
	{
		FileEntry[] rows = Vm.Tab?.Rows ?? Array.Empty<FileEntry>();
		if (rows.Length == 0)
		{
			return null;
		}
		CompareInfo compare = CultureInfo.InvariantCulture.CompareInfo;
		return Scan((string name) => compare.IsPrefix(name, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace)) ?? Scan((string name) => compare.IndexOf(name, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
		int? Scan(Func<string, bool> matches)
		{
			for (int i = ((!includeCurrent) ? 1 : 0); i < rows.Length + ((!includeCurrent) ? 1 : 0); i++)
			{
				int num = ((from + i * step) % rows.Length + rows.Length) % rows.Length;
				if (matches(rows[num].Name))
				{
					return num;
				}
			}
			return null;
		}
	}

	public void EndQuickSearch()
	{
		if (!(_quick == ""))
		{
			_quick = "";
			_quickTimer.Stop();
			Border quickBar = QuickBar;
			bool isVisible = (List.QuickSearchActive = false);
			quickBar.IsVisible = isVisible;
		}
	}

	public bool HandleQuickSearchKey(Key key)
	{
		if (_quick == "")
		{
			return false;
		}
		switch (key)
		{
		case Key.Escape:
			EndQuickSearch();
			return true;
		case Key.Back:
		{
			if (_quick.Length == 1)
			{
				EndQuickSearch();
				return true;
			}
			string quick = _quick;
			QuickSearch(quick.Substring(0, quick.Length - 1));
			return true;
		}
		case Key.Up:
		case Key.Down:
		{
			int? num = Find(_quick, List.CursorRow, (key == Key.Down) ? 1 : (-1), includeCurrent: false);
			if (num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				List.MoveTo(valueOrDefault);
			}
			_quickTimer.Stop();
			_quickTimer.Start();
			return true;
		}
		case Key.Tab:
		case Key.Return:
		case Key.PageUp:
		case Key.PageDown:
		case Key.End:
		case Key.Home:
		case Key.Left:
		case Key.Right:
		case Key.Insert:
		case Key.Delete:
			EndQuickSearch();
			return false;
		default:
			return false;
		}
	}

	private void ShowFilter(string text)
	{
		FilterBar.IsVisible = true;
		FilterBox.Text = text;
		FilterBox.Focus();
		FilterBox.CaretIndex = text.Length;
	}

	private void OnFilterChanged(object? sender, TextChangedEventArgs e)
	{
		if (!_settingFilter)
		{
			TabVm tab = Vm.Tab;
			if (tab != null)
			{
				tab.Filter = FilterBox.Text ?? "";
			}
		}
	}

	private void OnFilterKey(object? sender, KeyEventArgs e)
	{
		if (e.Key == Key.Escape)
		{
			ClearFilter();
		}
		else
		{
			Key key = e.Key;
			if ((key != Key.Return && key != Key.Down) || 1 == 0)
			{
				return;
			}
			List.Focus();
		}
		e.Handled = true;
	}

	public bool ClearFilter()
	{
		if (!FilterBar.IsVisible)
		{
			return false;
		}
		List.Focus();
		TabVm tab = Vm.Tab;
		if (tab != null)
		{
			tab.Filter = "";
		}
		FilterBar.IsVisible = false;
		return true;
	}

	private async void OnAddressKey(object? sender, KeyEventArgs e)
	{
		TabVm tab = Vm.Tab;
		if (tab == null)
		{
			return;
		}
		if (e.Key == Key.Escape)
		{
			Address.Text = tab.PathText;
			List.Focus();
			e.Handled = true;
		}
		if (e.Key != Key.Return)
		{
			return;
		}
		e.Handled = true;
		string text = Environment.ExpandEnvironmentVariables((Address.Text ?? "").Trim().Trim('"'));
		List.Focus();
		if (text == "" || text == tab.PathText)
		{
			return;
		}
		if (tab.FileSystem is LocalFileSystem || (Path.IsPathFullyQualified(text) && (OperatingSystem.IsWindows() || Directory.Exists(text))))
		{
			if (text.Length == 2 && text[1] == ':')
			{
				text += "\\";
			}
			await tab.GoAsync(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, Path.GetFullPath(text, (tab.FileSystem is LocalFileSystem) ? tab.Location.Path : "/")));
			return;
		}
		string text2 = tab.FileSystem.DisplayName + ":";
		string path;
		if (!text.StartsWith(text2, StringComparison.Ordinal))
		{
			path = text;
		}
		else
		{
			string text3 = text;
			int length = text2.Length;
			path = text3.Substring(length, text3.Length - length);
		}
		await tab.GoAsync(tab.Location with { Path = path });
	}

	private async void OnNewTab(object? sender, RoutedEventArgs e)
	{
		await Vm.AddTabAsync(Vm.Tab.Place);
	}

	private void OnCloseTab(object? sender, RoutedEventArgs e)
	{
		if ((sender as Control)?.DataContext is TabVm tab)
		{
			Vm.CloseTab(tab);
		}
	}

	private async void OnBack(object? sender, RoutedEventArgs e)
	{
		TabVm tab = Vm.Tab;
		if (tab != null)
		{
			await tab.BackAsync();
		}
	}

	private async void OnForward(object? sender, RoutedEventArgs e)
	{
		TabVm tab = Vm.Tab;
		if (tab != null)
		{
			await tab.ForwardAsync();
		}
	}

	private async void OnUp(object? sender, RoutedEventArgs e)
	{
		TabVm tab = Vm.Tab;
		if (tab != null)
		{
			await tab.UpAsync();
		}
	}
}
