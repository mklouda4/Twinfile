using System;
using System.CodeDom.Compiler;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

public partial class SearchWindow : Window, IServerWindow
{
	private sealed class Direct(Action<string> action) : IProgress<string>
	{
		public void Report(string value)
		{
			action(value);
		}
	}

	private readonly AppState _state;

	private readonly Place _place;

	bool IServerWindow.Uses(IFileSystem fs) => _place.Server == fs;

	private CancellationTokenSource? _search;

	public SearchList List { get; } = new SearchList();

	private SearchHit? Current
	{
		get
		{
			if (List.CursorRow >= List.Rows.Count)
			{
				return null;
			}
			return List.Rows[List.CursorRow];
		}
	}

	public event Action<Place, string>? Located;

	public event Action<IFileSystem, FileEntry>? ViewRequested;

	public SearchWindow()
		: this(new AppState(Path.GetTempPath()), new Place(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, "/")))
	{
	}

	public SearchWindow(AppState state, Place place)
	{
		_state = state;
		_place = place;
		InitializeComponent();
		Host.Children.Add(List.WithScrollBar());
		List.Root = place.Location.Path;
		RootText.Text = place.Display;
		StartButton.Content = L.T("Hledat");
		StartButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await StartAsync();
		};
		GoButton.Click += (object? _, RoutedEventArgs _) =>
		{
			Locate();
		};
		ViewButton.Click += (object? _, RoutedEventArgs _) =>
		{
			View();
		};
		List.Opened += (SearchHit _) =>
		{
			Locate();
		};
		AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
		Opened += (object? _, EventArgs _) =>
		{
			NameBox.Focus();
		};
		Closed += (object? _, EventArgs _) =>
		{
			_search?.Cancel();
		};
	}

	private void Locate()
	{
		SearchHit current = Current;
		if ((object)current != null)
		{
			Located?.Invoke(_place with
			{
				Location = _place.Location with
				{
					Path = current.Directory
				}
			}, current.Entry.Name);
		}
	}

	private void View()
	{
		SearchHit current = Current;
		if ((object)current != null)
		{
			FileEntry entry = current.Entry;
			if ((object)entry != null && !entry.IsDirectory)
			{
				ViewRequested?.Invoke(_place.Location.FileSystem, current.Entry);
			}
		}
	}

	private async void OnKey(object? sender, KeyEventArgs e)
	{
		bool flag = e.Source is TextBox;
		if (e.Key == Key.Escape)
		{
			if (_search != null)
			{
				_search.Cancel();
			}
			else
			{
				Close();
			}
		}
		else if ((e.Key == Key.Return) & flag)
		{
			await StartAsync();
		}
		else if (((e.Key == Key.Down) & flag) && List.Count > 0)
		{
			List.Focus();
		}
		else
		{
			if (!(_state.Shortcuts.Find(ShortcutScope.Main, e.Key, e.KeyModifiers) == "view"))
			{
				return;
			}
			View();
		}
		e.Handled = true;
	}

	public async Task StartAsync()
	{
		if (_search != null)
		{
			_search.Cancel();
			return;
		}
		SearchOptions options = new SearchOptions
		{
			Names = (NameBox.Text ?? ""),
			Text = (TextBox.Text ?? ""),
			MatchCase = (CaseBox.IsChecked == true),
			Recursive = (RecursiveBox.IsChecked == true),
			IncludeHidden = _state.Settings.ShowHidden
		};
		CancellationTokenSource search = (_search = new CancellationTokenSource());
		List.Rows.Clear();
		List.CursorRow = 0;
		List.Scroll = 0.0;
		StartButton.Content = L.T("Zastavit");
		ConcurrentQueue<SearchHit> hits = new ConcurrentQueue<SearchHit>();
		string folder = "";
		DispatcherTimer timer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(120L)
		};
		timer.Tick += (object? _, EventArgs _) =>
		{
			Flush();
			StatusText.Text = L.F($"Nalezeno {List.Count:#,0} · hledám v {folder}");
		};
		timer.Start();
		Stopwatch clock = Stopwatch.StartNew();
		string result = null;
		try
		{
			IFileSystem fs = _place.Location.FileSystem;
			SearchSummary searchSummary = await Task.Run(() => FileSearcher.RunAsync(_place.Location, options, hits.Enqueue, (FileEntry e, CancellationToken ct) => _state.MaterializeAsync(fs, e, ct), new Direct((string f) =>
			{
				folder = f;
			}), search.Token));
			result = L.F($"Nalezeno {List.Count + hits.Count:#,0} · prohledáno {searchSummary.Scanned:#,0} položek za {clock.Elapsed.TotalSeconds:0.0} s") + ((searchSummary.Errors.Count > 0) ? L.F($" · nejde přečíst {searchSummary.Errors.Count}") : "");
		}
		catch (OperationCanceledException)
		{
			result = L.T("Hledání zrušeno");
		}
		catch (Exception ex2)
		{
			result = ex2.Message;
		}
		finally
		{
			timer.Stop();
			Flush();
			StatusText.Text = result;
			StartButton.Content = L.T("Hledat");
			_search = null;
		}
		if (List.Count > 0)
		{
			List.Focus();
		}
		void Flush()
		{
			SearchHit result2;
			while (hits.TryDequeue(out result2))
			{
				List.Rows.Add(result2);
			}
			List.Refresh();
		}
	}
}
