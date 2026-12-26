using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Git;
using Twinfile.Core.Localization;

namespace Twinfile.App.Views;

/// <summary>Změny v repozitáři s commitem a historie větve.</summary>
public sealed class GitWindow : Window
{
	private const int HistoryLength = 200;

	private sealed class Row(GitChange change)
	{
		public GitChange Change => change;

		// Konflikt se musí nejdřív vyřešit, proto se sám nezaškrtne.
		public bool Chosen { get; set; } = change.State != GitState.Conflicted;
	}

	private readonly AppState _state;

	private readonly string _root;

	private readonly ListBox _changes = new ListBox();

	private readonly ListBox _history = new ListBox();

	private readonly CheckBox _all = new CheckBox();

	private readonly TextBox _message = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90.0 };

	private readonly Button _commit = new Button { Content = L.T("Commit") };

	private readonly Button _commitAndPush = new Button { Content = L.T("Commit a odeslat") };

	private readonly TextBlock _error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, IsVisible = false };

	private List<Row> _rows = new List<Row>();

	private bool _busy;

	/// <summary>Commit se povedl; true, když se má i odeslat na server.</summary>
	public event Action<bool>? Committed;

	public GitWindow(AppState state, string root)
	{
		_state = state;
		_root = root;
		Title = "Git – " + Path.GetFileName(root);
		Width = 720.0;
		Height = 620.0;
		MinWidth = 420.0;
		MinHeight = 380.0;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;

		_message.PlaceholderText = L.T("Popis změn");
		AutomationProperties.SetName(_message, L.T("Popis změn"));
		AutomationProperties.SetName(_changes, L.T("Změny"));
		AutomationProperties.SetName(_history, L.T("Historie"));
		_changes.ItemTemplate = new FuncDataTemplate<Row>((row, _) => row == null ? null : ChangeRow(row));
		_history.ItemTemplate = new FuncDataTemplate<GitCommit>((commit, _) => commit == null ? null : CommitRow(commit));

		TabControl tabs = new TabControl { Margin = new Thickness(12.0) };
		tabs.Items.Add(new TabItem { FontSize = 15.0, MinHeight = 34.0, Header = L.T("Změny"), Content = ChangesPage() });
		tabs.Items.Add(new TabItem { FontSize = 15.0, MinHeight = 34.0, Header = L.T("Historie"), Content = _history });
		Content = tabs;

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
		_changes.DoubleTapped += async (_, _) => await ShowDifferenceAsync();
		_changes.KeyDown += async (_, e) =>
		{
			if (e.Key == Key.Enter)
			{
				e.Handled = true;
				await ShowDifferenceAsync();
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
			_message.Focus();
		};
	}

	private Control ChangesPage()
	{
		StackPanel buttons = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Spacing = 8.0,
			HorizontalAlignment = HorizontalAlignment.Right,
			Children = { _commit, _commitAndPush }
		};
		StackPanel bottom = new StackPanel { Spacing = 8.0, Margin = new Thickness(0.0, 10.0, 0.0, 0.0), Children = { _message, _error, buttons } };
		DockPanel.SetDock(_all, Dock.Top);
		DockPanel.SetDock(bottom, Dock.Bottom);
		return new DockPanel { Children = { _all, bottom, _changes } };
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
		TextBlock state = new TextBlock { Classes = { "muted" }, Text = StateName(row.Change.State), Width = 90.0, VerticalAlignment = VerticalAlignment.Center };
		TextBlock path = new TextBlock
		{
			Text = row.Change.OldPath == null ? row.Change.Path : $"{row.Change.OldPath} → {row.Change.Path}",
			TextTrimming = TextTrimming.CharacterEllipsis,
			VerticalAlignment = VerticalAlignment.Center
		};
		ToolTip.SetTip(path, path.Text);
		DockPanel.SetDock(box, Dock.Left);
		DockPanel.SetDock(state, Dock.Left);
		return new DockPanel { Background = Brushes.Transparent, Children = { box, state, path } };
	}

	private static Control CommitRow(GitCommit commit)
	{
		TextBlock details = new TextBlock { Classes = { "muted" }, Text = $"{commit.Id} · {commit.Author} · {Format.Date(commit.TimeUtc)}" };
		TextBlock subject = new TextBlock { Text = commit.Subject, TextTrimming = TextTrimming.CharacterEllipsis };
		ToolTip.SetTip(subject, commit.Subject);
		return new StackPanel { Children = { subject, details } };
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

	private async Task LoadAsync()
	{
		GitSnapshot status = await Task.Run(() => GitClient.StatusAsync(_root)) ?? throw new IOException(L.T("Tahle složka není v repozitáři Gitu."));
		_rows = status.Changes.Select(c => new Row(c)).ToList();
		_changes.ItemsSource = _rows.ToList();
		UpdateButtons();
		_history.ItemsSource = await Task.Run(() => GitClient.LogAsync(_root, HistoryLength));
	}

	private void UpdateButtons()
	{
		int chosen = _rows.Count(r => r.Chosen);
		_all.IsChecked = chosen == 0 ? false : chosen == _rows.Count ? true : null;
		_all.IsEnabled = _rows.Count > 0;
		_all.Content = _rows.Count == 0 ? L.T("Nic se nezměnilo.") : L.F($"Vybráno {chosen} z {_rows.Count}");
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
			_error.Text = ex.Message;
			_error.IsVisible = true;
			return false;
		}
	}
}
