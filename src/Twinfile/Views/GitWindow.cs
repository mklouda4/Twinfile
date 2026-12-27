using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Git;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

/// <summary>Změny v repozitáři s commitem a historie všech větví.</summary>
public sealed class GitWindow : Window
{
	private const int HistoryLength = 1000;

	private sealed class Row(GitChange change)
	{
		public GitChange Change => change;

		// Konflikt se musí nejdřív vyřešit, proto se sám nezaškrtne.
		public bool Chosen { get; set; } = change.State != GitState.Conflicted;
	}

	private readonly AppState _state;

	private readonly string _root;

	private readonly ListBox _changes = new ListBox();

	private readonly GitHistoryList _history = new GitHistoryList();

	private readonly TextBox _commitMessage = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };

	private readonly ListBox _commitFiles = new ListBox();

	private CancellationTokenSource _detail = new CancellationTokenSource();

	private GitCommit? _shown;

	private readonly CheckBox _all = new CheckBox();

	private readonly TextBox _message = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90.0 };

	private readonly Button _commit = new Button { Content = L.T("Commit") };

	private readonly Button _commitAndPush = new Button { Content = L.T("Commit a odeslat") };

	private readonly Button _discard = new Button { Content = L.T("Zahodit vybrané…") };

	private readonly TextBlock _error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, IsVisible = false };

	private List<Row> _rows = new List<Row>();

	private bool _busy;

	/// <summary>Commit se povedl; true, když se má i odeslat na server.</summary>
	public event Action<bool>? Committed;

	/// <summary>Soubory na disku se změnily.</summary>
	public event Action? Discarded;

	/// <param name="history">Otevřít rovnou historii.</param>
	public GitWindow(AppState state, string root, bool history = false)
	{
		_state = state;
		_root = root;
		Title = "Git – " + Path.GetFileName(root);
		Width = 900.0;
		Height = 620.0;
		MinWidth = 420.0;
		MinHeight = 380.0;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;

		_message.PlaceholderText = L.T("Popis změn");
		AutomationProperties.SetName(_message, L.T("Popis změn"));
		AutomationProperties.SetName(_changes, L.T("Změny"));
		AutomationProperties.SetName(_history, L.T("Historie"));
		AutomationProperties.SetName(_commitMessage, L.T("Popis commitu"));
		AutomationProperties.SetName(_commitFiles, L.T("Soubory v commitu"));
		_commitFiles.ItemTemplate = new FuncDataTemplate<GitCommitFile>((file, _) => file == null ? null : new DockPanel
		{
			Background = Brushes.Transparent,
			Children = { StateLabel(file.State), PathLabel(file.Path, file.OldPath) }
		});
		_changes.ItemTemplate = new FuncDataTemplate<Row>((row, _) => row == null ? null : ChangeRow(row));

		TabControl tabs = new TabControl { Margin = new Thickness(12.0) };
		tabs.Items.Add(new TabItem { FontSize = 15.0, MinHeight = 34.0, Header = L.T("Změny"), Content = ChangesPage() });
		tabs.Items.Add(new TabItem { FontSize = 15.0, MinHeight = 34.0, Header = L.T("Historie"), Content = HistoryPage() });
		tabs.SelectedIndex = history ? 1 : 0;
		DockPanel.SetDock(_error, Dock.Bottom);
		_error.Margin = new Thickness(12.0, 0.0, 12.0, 12.0);
		Content = new DockPanel { Children = { _error, tabs } };

		_all.Click += (_, _) =>
		{
			bool chosen = _all.IsChecked == true;
			foreach (Row row in _rows)
			{
				row.Chosen = chosen;
			}
			_changes.ItemsSource = _rows.ToList();
			UpdateButtons();
		};
		_message.TextChanged += (_, _) => UpdateButtons();
		_commit.Click += async (_, _) => await CommitAsync(push: false);
		_commitAndPush.Click += async (_, _) => await CommitAsync(push: true);
		_discard.Click += async (_, _) => await DiscardAsync(_rows.Where(r => r.Chosen).Select(r => r.Change).ToList());
		_history.Selected += async commit => await ShowCommitAsync(commit);
		_commitFiles.DoubleTapped += async (_, _) => await ShowCommitDifferenceAsync();
		_commitFiles.KeyDown += async (_, e) =>
		{
			if (e.Key == Key.Enter)
			{
				e.Handled = true;
				await ShowCommitDifferenceAsync();
			}
		};
		_changes.DoubleTapped += async (_, _) => await ShowDifferenceAsync();
		_changes.KeyDown += async (_, e) =>
		{
			if (e.Key == Key.Enter)
			{
				e.Handled = true;
				await ShowDifferenceAsync();
			}
			else if (e.Key == Key.Delete && _changes.SelectedItem is Row { Change: var change })
			{
				e.Handled = true;
				await DiscardAsync(new[] { change });
			}
			else if (e.Key == Key.Space && _changes.SelectedItem is Row row)
			{
				e.Handled = true;
				int index = _changes.SelectedIndex;
				row.Chosen = !row.Chosen;
				_changes.ItemsSource = _rows.ToList();
				_changes.SelectedIndex = index;
				_changes.ContainerFromIndex(index)?.Focus();
				UpdateButtons();
			}
		};
		KeyDown += (_, e) =>
		{
			if (e.Key == Key.Escape)
			{
				Close();
			}
		};
		Opened += async (_, _) =>
		{
			await GuardAsync(LoadAsync);
			if (history)
			{
				_history.Focus();
			}
			else
			{
				_message.Focus();
			}
		};
	}

	private Control ChangesPage()
	{
		StackPanel buttons = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8.0,
			Children = { _commit, _commitAndPush }
		};
		DockPanel.SetDock(_discard, Dock.Left);
		DockPanel.SetDock(buttons, Dock.Right);
		DockPanel buttonRow = new DockPanel { LastChildFill = false, Children = { _discard, buttons } };
		StackPanel bottom = new StackPanel { Spacing = 8.0, Margin = new Thickness(0.0, 10.0, 0.0, 0.0), Children = { _message, buttonRow } };
		DockPanel.SetDock(_all, Dock.Top);
		DockPanel.SetDock(bottom, Dock.Bottom);
		return new DockPanel { Children = { _all, bottom, _changes } };
	}

	private Control HistoryPage()
	{
		Grid detail = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,8,3*"), Children = { _commitMessage, _commitFiles } };
		Grid.SetColumn(_commitFiles, 2);
		GridSplitter splitter = new GridSplitter { Height = 8.0, ResizeDirection = GridResizeDirection.Rows, Background = Brushes.Transparent };
		Control history = _history.WithScrollBar();
		Grid page = new Grid { RowDefinitions = new RowDefinitions("*,Auto,190"), Children = { history, splitter, detail } };
		Grid.SetRow(splitter, 1);
		Grid.SetRow(detail, 2);
		return page;
	}

	private Control ChangeRow(Row row)
	{
		CheckBox box = new CheckBox { IsChecked = row.Chosen, Focusable = false, MinHeight = 0.0 };
		AutomationProperties.SetName(box, row.Change.Path);
		box.IsCheckedChanged += (_, _) =>
		{
			row.Chosen = box.IsChecked == true;
			UpdateButtons();
		};
		DockPanel.SetDock(box, Dock.Left);
		MenuItem difference = new MenuItem { Header = L.T("Ukázat rozdíl") };
		difference.Click += async (_, _) =>
		{
			_changes.SelectedItem = row;
			await ShowDifferenceAsync();
		};
		MenuItem discard = new MenuItem { Header = L.T("Zahodit změny…"), InputGesture = new KeyGesture(Key.Delete) };
		discard.Click += async (_, _) => await DiscardAsync(new[] { row.Change });
		return new DockPanel
		{
			Background = Brushes.Transparent,
			Children = { box, StateLabel(row.Change.State), PathLabel(row.Change.Path, row.Change.OldPath) },
			ContextMenu = new ContextMenu { Items = { difference, discard } }
		};
	}

	private static Control StateLabel(GitState state)
	{
		TextBlock label = new TextBlock { Classes = { "muted" }, Text = StateName(state), Width = 90.0, VerticalAlignment = VerticalAlignment.Center };
		DockPanel.SetDock(label, Dock.Left);
		return label;
	}

	private static Control PathLabel(string path, string? oldPath)
	{
		TextBlock label = new TextBlock
		{
			Text = oldPath == null ? path : $"{oldPath} → {path}",
			TextTrimming = TextTrimming.CharacterEllipsis,
			VerticalAlignment = VerticalAlignment.Center
		};
		ToolTip.SetTip(label, label.Text);
		return label;
	}

	private static string StateName(GitState state)
	{
		return state switch
		{
			GitState.Untracked => L.T("nový"),
			GitState.Added => L.T("přidaný"),
			GitState.Deleted => L.T("smazaný"),
			GitState.Renamed => L.T("přejmenovaný"),
			GitState.Conflicted => L.T("konflikt"),
			_ => L.T("změněný")
		};
	}

	private async Task LoadChangesAsync()
	{
		GitSnapshot status = await Task.Run(() => GitClient.StatusAsync(_root)) ?? throw new IOException(L.T("Tahle složka není v repozitáři Gitu."));
		_rows = status.Changes.Select(c => new Row(c)).ToList();
		_changes.ItemsSource = _rows.ToList();
		UpdateButtons();
	}

	private async Task LoadAsync()
	{
		await LoadChangesAsync();
		_history.Rows = await Task.Run(async () => GitGraph.Layout(await GitClient.LogAsync(_root, HistoryLength)));
	}

	private void UpdateButtons()
	{
		int chosen = _rows.Count(r => r.Chosen);
		_all.IsChecked = chosen == 0 ? false : chosen == _rows.Count ? true : null;
		_all.IsEnabled = _rows.Count > 0;
		_all.Content = _rows.Count == 0 ? L.T("Nic se nezměnilo.") : L.F($"Vybráno {chosen} z {_rows.Count}");
		_discard.IsEnabled = !_busy && chosen > 0;
		_commit.IsEnabled = _commitAndPush.IsEnabled = !_busy && chosen > 0 && !string.IsNullOrWhiteSpace(_message.Text);
	}

	private async Task CommitAsync(bool push)
	{
		List<GitChange> chosen = _rows.Where(r => r.Chosen).Select(r => r.Change).ToList();
		bool all = chosen.Count == _rows.Count;
		string message = _message.Text!.Trim();
		_busy = true;
		UpdateButtons();
		bool done = await GuardAsync(() => Task.Run(() => GitClient.CommitAsync(_root, chosen, all, message)));
		_busy = false;
		UpdateButtons();
		if (done)
		{
			Close();
			Committed?.Invoke(push);
		}
	}

	private async Task DiscardAsync(IReadOnlyList<GitChange> changes)
	{
		if (_busy || changes.Count == 0)
		{
			return;
		}
		string what = changes.Count == 1 ? L.F($"Zahodit změny v souboru „{changes[0].Path}“?") : L.F($"Zahodit změny v {Format.Items(changes.Count)}?");
		string where = RecycleBin.IsSupported ? L.T("Současná podoba souborů skončí v koši.") : L.T("Tohle nejde vrátit.");
		if (!await Dialogs.ConfirmAsync(this, L.T("Zahodit změny"), what + "\n" + where, L.T("Zahodit")))
		{
			return;
		}
		_busy = true;
		UpdateButtons();
		await GuardAsync(() => Task.Run(() => GitClient.DiscardAsync(_root, changes, RecycleBin.IsSupported ? RecycleBin.SendAsync : DeleteAsync)));
		_busy = false;
		HashSet<string> unchosen = _rows.Where(r => !r.Chosen).Select(r => r.Change.Path).ToHashSet();
		string? error = _error.IsVisible ? _error.Text : null;
		await GuardAsync(LoadChangesAsync);
		foreach (Row row in _rows.Where(r => unchosen.Contains(r.Change.Path)))
		{
			row.Chosen = false;
		}
		_changes.ItemsSource = _rows.ToList();
		UpdateButtons();
		if (error != null)
		{
			ShowError(error);
		}
		Discarded?.Invoke();
	}

	private static Task DeleteAsync(IReadOnlyCollection<string> paths)
	{
		foreach (string path in paths)
		{
			if (Directory.Exists(path))
			{
				Directory.Delete(path, recursive: true);
			}
			else
			{
				File.Delete(path);
			}
		}
		return Task.CompletedTask;
	}

	private async Task ShowCommitAsync(GitCommit commit)
	{
		_detail.Cancel();
		CancellationTokenSource current = _detail = new CancellationTokenSource();
		try
		{
			// Při držení šipky nepouštět git pro každý řádek.
			await Task.Delay(120, current.Token);
			(string message, IReadOnlyList<GitCommitFile> files) = await Task.Run(async () =>
				(await GitClient.MessageAsync(_root, commit, current.Token), await GitClient.FilesAsync(_root, commit, current.Token)), current.Token);
			if (!current.IsCancellationRequested)
			{
				_shown = commit;
				_commitMessage.Text = message;
				_commitFiles.ItemsSource = files;
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (IOException ex)
		{
			ShowError(ex.Message);
		}
	}

	private async Task ShowCommitDifferenceAsync()
	{
		if (_shown is not { } commit || _commitFiles.SelectedItem is not GitCommitFile file)
		{
			return;
		}
		await GuardAsync(async () =>
		{
			string name = Path.GetFileName(file.Path);
			byte[]? before = commit.Parents.Count == 0 ? null : await Task.Run(() => GitClient.CommittedAsync(_root, file.OldPath ?? file.Path, commit.Parents[0]));
			byte[]? after = await Task.Run(() => GitClient.CommittedAsync(_root, file.Path, commit.Id));
			LocalFileSystem disk = LocalFileSystem.Instance;
			FileEntry left = (await disk.FindAsync(await _state.WriteTempAsync(name, before ?? Array.Empty<byte>())))!;
			FileEntry right = (await disk.FindAsync(await _state.WriteTempAsync(name, after ?? Array.Empty<byte>())))!;
			await DiffWindow.OpenAsync(this, _state, disk, left, disk, right, L.F($"{name} před commitem {commit.ShortId}"), L.F($"{name} v commitu {commit.ShortId}"));
		});
	}

	private async Task ShowDifferenceAsync()
	{
		if (_changes.SelectedItem is not Row { Change: var change } || change.Path.EndsWith('/'))
		{
			return;
		}
		await GuardAsync(async () =>
		{
			string name = Path.GetFileName(change.Path);
			string current = Path.Combine(_root, change.Path.Replace('/', Path.DirectorySeparatorChar));
			byte[] committed = await Task.Run(() => GitClient.CommittedAsync(_root, change.OldPath ?? change.Path)) ?? Array.Empty<byte>();
			string before = await _state.WriteTempAsync(name, committed);
			string after = File.Exists(current) ? current : await _state.WriteTempAsync(name, Array.Empty<byte>());
			LocalFileSystem disk = LocalFileSystem.Instance;
			await DiffWindow.OpenAsync(this, _state, disk, (await disk.FindAsync(before))!, disk, (await disk.FindAsync(after))!, L.F($"{name} v posledním commitu"), current);
		});
	}

	private async Task<bool> GuardAsync(Func<Task> action)
	{
		_error.IsVisible = false;
		try
		{
			await action();
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			ShowError(ex.Message);
			return false;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
	}

	private void ShowError(string message)
	{
		_error.Text = message;
		_error.IsVisible = true;
	}
}
