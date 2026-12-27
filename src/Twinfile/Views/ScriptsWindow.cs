using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

/// <summary>Přidání, úprava a smazání vlastních skriptů. Ukládá se samo při přechodu na jiný skript a při zavření.</summary>
public sealed class ScriptsWindow : Window
{
	private readonly ScriptLibrary _library;

	private readonly TreeView _tree = new TreeView();

	private readonly TextBox _name = new TextBox();

	private readonly TextBox _section = new TextBox { PlaceholderText = L.T("Například Git/Větve") };

	private readonly ComboBox _kind = new ComboBox { ItemsSource = Shell.Available.Select(Shell.Name).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };

	private readonly TextBox _text = new TextBox
	{
		AcceptsReturn = true,
		AcceptsTab = true,
		TextWrapping = TextWrapping.NoWrap,
		VerticalContentAlignment = VerticalAlignment.Top,
		FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace")
	};

	private readonly Button _delete = new Button { Content = L.T("Smazat") };

	private Script? _current;

	/// <summary>Podoba polí po načtení, podle ní se pozná změna.</summary>
	private (string?, string?, int, string?) _loaded;

	private bool _filling;

	private bool _closeAnyway;

	private (string?, string?, int, string?) Fields => (_name.Text, _section.Text, _kind.SelectedIndex, _text.Text);

	public ScriptsWindow(ScriptLibrary library)
	{
		_library = library;
		Title = L.T("Skripty");
		Width = 860.0;
		Height = 560.0;
		MinWidth = 560.0;
		MinHeight = 380.0;
		ShowInTaskbar = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		AutomationProperties.SetName(_tree, L.T("Skripty"));

		Button add = new Button { Content = L.T("Nový") };
		Button close = new Button { Content = L.T("Zavřít"), IsCancel = true };
		StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0, Children = { add, _delete } };
		DockPanel.SetDock(close, Dock.Right);
		DockPanel buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0.0, 12.0, 0.0, 0.0), Children = { left, close } };

		Grid head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*,10,190") };
		Field(head, 0, L.T("Název"), _name);
		Field(head, 2, L.T("Sekce"), _section);
		Field(head, 4, L.T("Typ"), _kind);
		AutomationProperties.SetName(_text, L.T("Text skriptu"));
		TextBlock note = new TextBlock
		{
			Classes = { "muted" },
			Text = L.T("Skript se spustí v otevřené složce a označené soubory dostane jako parametry. Změny se ukládají samy."),
			TextWrapping = TextWrapping.Wrap,
			Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
		};
		DockPanel.SetDock(head, Dock.Top);
		DockPanel.SetDock(note, Dock.Bottom);
		_text.Margin = new Thickness(0.0, 10.0, 0.0, 0.0);
		DockPanel form = new DockPanel { Margin = new Thickness(12.0, 0.0, 0.0, 0.0), Children = { head, note, _text } };
		Grid.SetColumn(form, 1);
		Border list = new Border { BorderThickness = new Thickness(1.0), CornerRadius = new CornerRadius(5.0), ClipToBounds = true, Child = _tree };
		list.Bind(Border.BorderBrushProperty, this.GetResourceObservable("Line"));
		list.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface"));
		Grid body = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*"), Children = { list, form } };
		DockPanel.SetDock(buttons, Dock.Bottom);
		Content = new DockPanel { Margin = new Thickness(14.0), Children = { buttons, body } };

		_tree.SelectionChanged += (_, _) =>
		{
			if (!_filling && _tree.SelectedItem is TreeViewItem { Tag: Script script } && script != _current)
			{
				// Strom se během výběru nesmí přestavět.
				Dispatcher.UIThread.Post(async () => await SwitchAsync(script));
			}
		};
		add.Click += async (_, _) => await SwitchAsync(null);
		_delete.Click += async (_, _) => await DeleteAsync();
		close.Click += (_, _) => Close();
		Closing += async (_, e) =>
		{
			if (!_closeAnyway && Store() is { } problem)
			{
				e.Cancel = true;
				if (await Dialogs.ConfirmAsync(this, L.T("Nepovedlo se"), problem, L.T("Přesto zavřít")))
				{
					_closeAnyway = true;
					Close();
				}
			}
		};
		Opened += (_, _) => (_current == null ? (Control)_name : _text).Focus();
		Fill(_library.All().FirstOrDefault());
	}

	private static void Field(Grid grid, int column, string label, Control input)
	{
		AutomationProperties.SetName(input, label);
		StackPanel field = new StackPanel { Spacing = 3.0, Children = { new TextBlock { Text = label }, input } };
		Grid.SetColumn(field, column);
		grid.Children.Add(field);
	}

	private async Task SwitchAsync(Script? next)
	{
		string? problem = Store();
		if (problem == null)
		{
			try
			{
				Fill(next);
				if (next == null)
				{
					_name.Focus();
				}
				return;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				problem = ex.Message;
			}
		}
		BuildTree();
		await Dialogs.MessageAsync(this, L.T("Nepovedlo se"), problem);
	}

	/// <summary>Uloží rozepsaný skript. Vrátí chybu, nebo null.</summary>
	private string? Store()
	{
		if (Fields == _loaded || (_current == null && string.IsNullOrWhiteSpace(_name.Text) && string.IsNullOrWhiteSpace(_text.Text)))
		{
			return null;
		}
		try
		{
			_current = _library.Save(_current, _section.Text ?? "", _name.Text ?? "", Shell.Available[_kind.SelectedIndex], _text.Text ?? "");
			_loaded = Fields;
			return null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return ex.Message;
		}
	}

	private void Fill(Script? script)
	{
		string text = script == null ? "" : ScriptLibrary.ReadText(script);
		// Nový skript se nejspíš přidává vedle toho, který byl otevřený.
		string? section = script?.Section ?? _section.Text;
		ShellKind kind = script?.Kind ?? (_current?.Kind ?? Default);
		_current = script;
		_name.Text = script?.Name ?? "";
		_section.Text = section ?? "";
		_kind.SelectedIndex = Shell.Available.ToList().IndexOf(kind);
		// Vypnutím se zahodí historie, jinak by Ctrl+Z vrátilo text předchozího skriptu.
		_text.IsUndoEnabled = false;
		_text.Text = text;
		_text.IsUndoEnabled = true;
		_text.CaretIndex = 0;
		_loaded = Fields;
		_delete.IsEnabled = script != null;
		BuildTree();
	}

	private static ShellKind Default => OperatingSystem.IsWindows() ? ShellKind.PowerShell : ShellKind.Bash;

	private void BuildTree()
	{
		_filling = true;
		HashSet<string> collapsed = Sections(_tree.Items).Where(s => !s.IsExpanded).Select(s => (string)s.Tag!).ToHashSet();
		_tree.Items.Clear();
		Dictionary<string, TreeViewItem> sections = new Dictionary<string, TreeViewItem>();
		IReadOnlyList<Script> scripts = _library.All();
		// Podsekce jsou první, stejně jako v nabídce.
		foreach (string section in scripts.Select(s => s.Section).Where(s => s != "").Distinct())
		{
			Section(section);
		}
		foreach (Script script in scripts)
		{
			TextBlock type = new TextBlock { Classes = { "muted" }, Text = ShortName(script.Kind), Margin = new Thickness(8.0, 0.0, 0.0, 0.0) };
			TreeViewItem item = new TreeViewItem
			{
				Tag = script,
				FontWeight = FontWeight.Normal,
				Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = script.Name }, type } }
			};
			AutomationProperties.SetName(item, script.Name + ", " + ShortName(script.Kind));
			(script.Section == "" ? _tree.Items : Section(script.Section).Items).Add(item);
			if (script == _current)
			{
				_tree.SelectedItem = item;
			}
		}
		_filling = false;

		TreeViewItem Section(string path)
		{
			if (sections.TryGetValue(path, out TreeViewItem? known))
			{
				return known;
			}
			int end = path.LastIndexOf('/');
			bool isOpen = !collapsed.Contains(path) || _current?.Section == path || _current?.Section.StartsWith(path + "/", StringComparison.Ordinal) == true;
			TreeViewItem item = new TreeViewItem { Header = path[(end + 1)..], Tag = path, IsExpanded = isOpen, FontWeight = FontWeight.DemiBold };
			(end < 0 ? _tree.Items : Section(path[..end]).Items).Add(item);
			return sections[path] = item;
		}
	}

	private static IEnumerable<TreeViewItem> Sections(IEnumerable<object?> items)
	{
		return items.OfType<TreeViewItem>().Where(i => i.Tag is string).SelectMany(i => Sections(i.Items).Prepend(i));
	}

	public static string ShortName(ShellKind kind)
	{
		return kind switch
		{
			ShellKind.PowerShell => "PowerShell",
			ShellKind.Pwsh => "PowerShell 7",
			_ => Shell.Name(kind)
		};
	}

	private async Task DeleteAsync()
	{
		if (_current is not { } script)
		{
			return;
		}
		// Z koše jde skript vrátit, proto se ptá jen tam, kde koš není.
		bool bin = RecycleBin.IsAvailable(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, script.Path));
		if (!bin && !await Dialogs.ConfirmAsync(this, L.T("Smazat"), L.F($"Smazat {"„" + script.Name + "“"} natrvalo? Tohle nejde vrátit."), L.T("Smazat natrvalo")))
		{
			return;
		}
		try
		{
			if (bin)
			{
				await RecycleBin.SendAsync([script.Path]);
			}
			else
			{
				File.Delete(script.Path);
			}
			_library.RemoveEmptySections(script);
			Fill(_library.All().FirstOrDefault());
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			await Dialogs.MessageAsync(this, L.T("Nepovedlo se"), ex.Message);
		}
	}
}
