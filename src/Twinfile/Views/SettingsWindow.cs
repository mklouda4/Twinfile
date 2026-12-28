using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.Core;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

public partial class SettingsWindow : Window
{
	private readonly AppState _state;

	private readonly Dictionary<string, string> _shortcuts;

	private readonly ExplorerReplacement? _explorer = ExplorerReplacement.ForCurrentApp();

	private string _theme;

	private bool _saved;

	private readonly CancellationTokenSource _closed = new CancellationTokenSource();

	/// <summary>Stažený instalátor nové verze, který má hlavní okno po zavření nastavení spustit.</summary>
	public (Update Update, string Setup)? Downloaded { get; private set; }

	private string SchemeId => TerminalScheme.All[Math.Max(0, SchemeBox.SelectedIndex)].Id;

	public SettingsWindow()
		: this(new AppState(Path.Combine(Path.GetTempPath(), "Twinfile-design")))
	{
	}

	public SettingsWindow(AppState state)
	{
		_state = state;
		InitializeComponent();
		VersionText.Text = "Twinfile " + AppInfo.Version;
		Settings s = state.Settings;
		LanguageBox.ItemsSource = L.Available.Select(((string Code, string Name) a) => a.Name).Prepend(L.T("Podle systému")).ToList();
		LanguageBox.SelectedIndex = L.Available.ToList().FindIndex(((string Code, string Name) a) => a.Code == s.Language) + 1;
		_theme = (ColorTheme.All.Any((ColorTheme t) => t.Id == s.Theme) ? s.Theme : "Default");
		BuildThemes();
		BuildNews();
		ShowUpdate();
		CheckButton.Click += async (object? _, RoutedEventArgs _) => await UpdateWorkAsync(CheckAsync);
		UpdateButton.Click += async (object? _, RoutedEventArgs _) => await UpdateWorkAsync(UpdateAsync);
		Closed += (object? _, EventArgs _) => _closed.Cancel();
		FontBox.Value = (decimal)s.FontSize;
		FontBox.ValueChanged += (object? _, NumericUpDownValueChangedEventArgs _) =>
		{
			Preview();
		};
		Closed += (object? _, EventArgs _) =>
		{
			if (!_saved)
			{
				Preview(s.Theme, s.FontSize);
			}
		};
		_shortcuts = Shortcuts.All.ToDictionary((CommandInfo c) => c.Id, (CommandInfo c) => state.Shortcuts.Get(c.Id));
		BuildShortcuts();
		ResetShortcuts.Click += (object? _, RoutedEventArgs _) =>
		{
			foreach (CommandInfo item in Shortcuts.All)
			{
				_shortcuts[item.Id] = item.Default;
			}
			BuildShortcuts();
		};
		TypingBox.ItemsSource = new string[3]
		{
			L.T("Skočí na soubor (rychlé hledání)"),
			L.T("Filtruje seznam"),
			L.T("Píše do příkazové řádky")
		};
		TypingBox.SelectedIndex = (int)s.Typing;
		HiddenBox.IsChecked = s.ShowHidden;
		FolderSizesBox.IsChecked = s.FolderSizes;
		UpdatesBox.IsChecked = s.CheckUpdates;
		AutoUpdatePart.IsVisible = Updates.CanInstall;
		AutoUpdateBox.IsChecked = s.AutoUpdate;
		AutoUpdateTime.SelectedTime = s.AutoUpdateTime.ToTimeSpan();
		CommanderSidebarBox.IsChecked = s.CommanderSidebar;
		ExplorerSidebarBox.IsChecked = s.ExplorerSidebar;
		QuickBox.IsChecked = s.ShowQuickAccess;
		ComputerBox.IsChecked = s.ShowComputer;
		ServersBox.IsChecked = s.ShowServers;
		ViewerText.Text = s.Viewer;
		EditorText.Text = s.Editor;
		EditorText.PlaceholderText = (OperatingSystem.IsWindows() ? L.T("Poznámkový blok") : L.T("Výchozí program v systému"));
		ExplorerPart.IsVisible = _explorer != null;
		ExplorerBox.IsChecked = _explorer?.IsEnabled == true;
		ConfirmCopyBox.IsChecked = s.ConfirmCopy;
		ConfirmRecycleBox.IsChecked = s.ConfirmRecycle;
		SchemeBox.ItemsSource = TerminalScheme.All.Select((TerminalScheme t) => L.T(t.Name)).ToList();
		SchemeBox.SelectedIndex = Math.Max(0, TerminalScheme.All.ToList().FindIndex((TerminalScheme t) => t.Id == s.TerminalScheme));
		BackPicker.Color = (Color.TryParse(s.TerminalBack, out var color) ? color : Colors.Black);
		InkPicker.Color = (Color.TryParse(s.TerminalInk, out var color2) ? color2 : Colors.White);
		SchemeBox.SelectionChanged += (object? _, SelectionChangedEventArgs _) =>
		{
			ShowScheme();
		};
		BackPicker.ColorChanged += (object? _, ColorChangedEventArgs _) =>
		{
			ShowScheme();
		};
		InkPicker.ColorChanged += (object? _, ColorChangedEventArgs _) =>
		{
			ShowScheme();
		};
		ShowScheme();
		CommandLineBox.IsChecked = s.ShowCommandLine;
		ShellBox.ItemsSource = Shell.Available.Select(Shell.Name).ToList();
		ShellBox.SelectedIndex = Math.Max(0, Shell.Available.ToList().IndexOf(s.Shell));
		foreach (EditorRule editorRule in s.EditorRules)
		{
			AddRuleRow(editorRule);
		}
		ViewerBrowse.Click += async (object? _, RoutedEventArgs _) =>
		{
			await BrowseAsync(ViewerText);
		};
		EditorBrowse.Click += async (object? _, RoutedEventArgs _) =>
		{
			await BrowseAsync(EditorText);
		};
		AddRule.Click += (object? _, RoutedEventArgs _) =>
		{
			AddRuleRow(new EditorRule()).Focus();
		};
		SaveButton.Click += (object? _, RoutedEventArgs _) =>
		{
			Save();
		};
		CancelButton.Click += (object? _, RoutedEventArgs _) =>
		{
			Close(false);
		};
	}

	private void Preview()
	{
		Preview(_theme, (double)(FontBox.Value ?? 13m));
	}

	private static void Preview(string theme, double fontSize)
	{
		RowCanvas.FontSizeSetting = fontSize;
		ColorTheme.Apply(theme);
	}

	private void BuildThemes()
	{
		foreach (string id in ColorTheme.All.Select((ColorTheme t) => t.Id).Prepend("Default"))
		{
			ColorTheme colorTheme = ColorTheme.Resolve(id);
			Border item = new Border
			{
				Width = 142.0,
				Background = B(colorTheme.Back),
				BorderBrush = B(colorTheme.Line),
				BorderThickness = new Thickness(1.0),
				CornerRadius = new CornerRadius(4.0),
				ClipToBounds = true,
				Child = new StackPanel
				{
					Children = 
					{
						(Control)Line(L.T("Dokumenty"), colorTheme.Folder),
						(Control)Line("smlouva.pdf", colorTheme.Ink, colorTheme.Selection),
						(Control)Line("faktura.xlsx", colorTheme.Marked),
						(Control)Line("12 kB", colorTheme.Muted)
					}
				}
			};
			RadioButton choice = new RadioButton
			{
				GroupName = "theme",
				IsChecked = (id == _theme),
				Tag = id,
				Content = new StackPanel
				{
					Spacing = 5.0,
					Children = 
					{
						(Control)item,
						(Control)new TextBlock
						{
							Text = ((id == "Default") ? L.T("Podle systému") : L.T(colorTheme.Name))
						}
					}
				}
			};
			choice.IsCheckedChanged += (object? _, RoutedEventArgs _) =>
			{
				if (choice.IsChecked == true)
				{
					_theme = id;
					Preview();
					ShowScheme();
				}
			};
			ThemePanel.Children.Add(choice);
		}
		static IBrush B(string c)
		{
			return new SolidColorBrush(Color.Parse(c));
		}
		static TextBlock Line(string text, string color, string? back = null)
		{
			return new TextBlock
			{
				Text = text,
				Foreground = B(color),
				Background = ((back == null) ? null : B(back)),
				FontSize = 11.0,
				Padding = new Thickness(6.0, 1.0)
			};
		}
	}

	private static string Hex(Color c)
	{
		return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
	}

	private void ShowScheme()
	{
		CustomColors.IsVisible = SchemeId == "Custom";
		TerminalScheme? terminalScheme = TerminalScheme.Resolve(SchemeId, Hex(BackPicker.Color), Hex(InkPicker.Color));
		SchemeSample.Background = ((terminalScheme is null) ? Palette.Current.Back : Brush.Parse(terminalScheme.Back));
		SchemeText.Foreground = ((terminalScheme is null) ? Palette.Current.Ink : Brush.Parse(terminalScheme.Ink));
	}

	private void BuildShortcuts()
	{
		ShortcutRows.Children.Clear();
		ShortcutScope[] values = Enum.GetValues<ShortcutScope>();
		foreach (ShortcutScope scope in values)
		{
			Avalonia.Controls.Controls children = ShortcutRows.Children;
			TextBlock textBlock = new TextBlock();
			TextBlock textBlock2 = textBlock;
			textBlock2.Text = scope switch
			{
				ShortcutScope.Main => L.T("Hlavní okno"), 
				ShortcutScope.Compare => L.T("Porovnání složek"), 
				_ => L.T("Porovnání souborů"), 
			};
			textBlock.FontWeight = FontWeight.DemiBold;
			textBlock.Margin = new Thickness(0.0, 10.0, 0.0, 4.0);
			children.Add(textBlock);
			foreach (CommandInfo item in Shortcuts.All.Where((CommandInfo c) => c.Scope == scope))
			{
				ShortcutRows.Children.Add(ShortcutRow(item));
			}
		}
	}

	private Grid ShortcutRow(CommandInfo command)
	{
		TextBlock item = new TextBlock
		{
			Text = L.T(command.Name),
			VerticalAlignment = VerticalAlignment.Center
		};
		Button keys = new Button
		{
			Width = 170.0,
			HorizontalContentAlignment = HorizontalAlignment.Center,
			Tag = command.Id
		};
		Button button = new Button
		{
			Content = "×",
			Margin = new Thickness(6.0, 0.0, 0.0, 0.0)
		};
		ToolTip.SetTip(button, L.T("Bez zkratky"));
		bool capturing = false;
		Show();
		keys.Click += (object? _, RoutedEventArgs _) =>
		{
			capturing = true;
			keys.Content = L.T("Stiskni klávesy…");
		};
		keys.LostFocus += (object? _, FocusChangedEventArgs _) =>
		{
			Show();
		};
		keys.AddHandler(InputElement.KeyDownEvent, (object? _, KeyEventArgs e) =>
		{
			if (capturing)
			{
				e.Handled = true;
				Key key = e.Key;
				if (((uint)(key - 70) > 1u && (uint)(key - 116) > 5u && key != Key.System) || 1 == 0)
				{
					if (e.Key == Key.Escape)
					{
						Show();
					}
					else
					{
						string pressed = Shortcuts.Format(e.Key, e.KeyModifiers);
						CommandInfo? commandInfo = Shortcuts.All.FirstOrDefault((CommandInfo c) => c.Scope == command.Scope && c.Id != command.Id && _shortcuts[c.Id] == pressed);
						string? text = Shortcuts.Problem(command.Scope, pressed) ?? ((commandInfo is null) ? null : L.F($"{Shortcuts.Display(pressed)} už používá „{L.T(commandInfo.Name)}“. Nejdřív ji tam zruš."));
						Problem.IsVisible = false;
						if (text == null)
						{
							_shortcuts[command.Id] = pressed;
						}
						else
						{
							Fail(text);
						}
						Show();
					}
				}
			}
		}, RoutingStrategies.Tunnel);
		button.Click += (object? _, RoutedEventArgs _) =>
		{
			_shortcuts[command.Id] = "";
			Show();
		};
		Grid result = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
			Children = 
			{
				(Control)item,
				(Control)keys,
				(Control)button
			}
		};
		Grid.SetColumn(keys, 1);
		Grid.SetColumn(button, 2);
		return result;
		void Show()
		{
			capturing = false;
			Button button2 = keys;
			string text = _shortcuts[command.Id];
			button2.Content = ((text != null && text.Length > 0) ? Shortcuts.Display(text) : "–");
		}
	}

	private TextBox AddRuleRow(EditorRule rule)
	{
		TextBox textBox = new TextBox
		{
			Text = rule.Extensions,
			PlaceholderText = "png jpg",
			Width = 130.0
		};
		TextBox program = new TextBox
		{
			Text = rule.Program,
			PlaceholderText = L.T("Program"),
			Margin = new Thickness(6.0, 0.0)
		};
		Button button = new Button
		{
			Content = L.T("Vybrat…")
		};
		Button button2 = new Button
		{
			Content = L.T("Odebrat"),
			Margin = new Thickness(6.0, 0.0, 0.0, 0.0)
		};
		Grid row = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
			Tag = (textBox, program)
		};
		Control[] array = new Control[4] { textBox, program, button, button2 };
		for (int i = 0; i < array.Length; i++)
		{
			Grid.SetColumn(array[i], i);
			row.Children.Add(array[i]);
		}
		button.Click += async (object? _, RoutedEventArgs _) =>
		{
			await BrowseAsync(program);
		};
		button2.Click += (object? _, RoutedEventArgs _) =>
		{
			Rules.Children.Remove(row);
		};
		Rules.Children.Add(row);
		return textBox;
	}

	private async Task BrowseAsync(TextBox target)
	{
		FilePickerOpenOptions filePickerOpenOptions = new FilePickerOpenOptions
		{
			Title = L.T("Vyber program")
		};
		if (OperatingSystem.IsWindows())
		{
			filePickerOpenOptions.FileTypeFilter = new FilePickerFileType[] { new FilePickerFileType(L.T("Programy"))
			{
				Patterns = new string[] { "*.exe" }
			} };
		}
		IReadOnlyList<IStorageFile> readOnlyList = await StorageProvider.OpenFilePickerAsync(filePickerOpenOptions);
		if (readOnlyList != null && readOnlyList.Count == 1)
		{
			IStorageFile item = readOnlyList[0];
			string? text = item.TryGetLocalPath();
			if (text != null)
			{
				target.Text = text;
			}
		}
	}

	private static string? Program(TextBox box)
	{
		if (!string.IsNullOrWhiteSpace(box.Text))
		{
			return box.Text.Trim().Trim('"');
		}
		return null;
	}

	/// <summary>Otevře se rovnou na novinkách, kde je i aktualizace.</summary>
	public void SelectNews()
	{
		Pages.SelectedItem = NewsPage;
	}

	private void ShowUpdate(bool isChecked = false)
	{
		Update? update = _state.Updates.Available;
		UpdateNotes.Children.Clear();
		UpdateButton.IsVisible = update != null;
		CheckButton.IsVisible = update == null;
		if (update == null)
		{
			UpdateTitle.Text = isChecked ? L.T("Máš poslední verzi.") : "Twinfile " + AppInfo.Version;
			return;
		}
		UpdateTitle.Text = L.F($"Vyšla nová verze {update.Version}");
		UpdateButton.Content = Updates.CanInstall ? L.T("Aktualizovat") : L.T("Otevřít stránku ke stažení");
		foreach (string line in update.Notes.Split('\n').Where((string l) => l.TrimStart().StartsWith("- ", StringComparison.Ordinal)))
		{
			bool isDetail = line.StartsWith(' ');
			UpdateNotes.Children.Add(new TextBlock
			{
				Text = (isDetail ? "• " : "") + line.TrimStart()[2..].Trim().Trim('*'),
				FontWeight = isDetail ? FontWeight.Normal : FontWeight.DemiBold,
				TextWrapping = TextWrapping.Wrap
			});
		}
	}

	private async Task UpdateWorkAsync(Func<Task> work)
	{
		UpdateProblem.IsVisible = false;
		UpdateButton.IsEnabled = CheckButton.IsEnabled = false;
		try
		{
			await work();
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or UnauthorizedAccessException)
		{
			ShowUpdate();
			UpdateProblem.Text = L.F($"Nepovedlo se to: {ex.Message}");
			UpdateProblem.IsVisible = true;
		}
		finally
		{
			UpdateButton.IsEnabled = CheckButton.IsEnabled = true;
		}
	}

	private async Task CheckAsync()
	{
		await _state.Updates.CheckAsync(_closed.Token);
		ShowUpdate(isChecked: true);
	}

	private async Task UpdateAsync()
	{
		if (_state.Updates.Available is not { } update)
		{
			return;
		}
		if (!Updates.CanInstall)
		{
			await Launcher.LaunchUriAsync(new Uri(update.Page));
			return;
		}
		Progress<double> progress = new Progress<double>((double part) => UpdateButton.Content = L.F($"Stahuji… {part:P0}"));
		string setup = await _state.Updates.DownloadAsync(update, progress, _closed.Token);
		Downloaded = (update, setup);
		Close(false);
	}

	private void BuildNews()
	{
		IReadOnlyList<Release> releases = Changelog.Load();
		if (releases.Count == 0)
		{
			News.Children.Add(Line(L.T("Seznam novinek má jen vydaná verze.")));
			return;
		}
		foreach (Release release in releases)
		{
			News.Children.Add(new TextBlock
			{
				Text = release.Version + " · " + release.Date.ToString("d", Format.Culture),
				FontSize = 16.0,
				FontWeight = FontWeight.DemiBold,
				Margin = new Thickness(0.0, News.Children.Count == 0 ? 0.0 : 16.0, 0.0, 0.0)
			});
			if (release.Changes.Count == 0)
			{
				News.Children.Add(Line(L.T("Vnitřní úpravy bez viditelných změn.")));
			}
			foreach (Change change in release.Changes)
			{
				News.Children.Add(new TextBlock { Text = change.Title, FontWeight = FontWeight.DemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0.0, 4.0, 0.0, 0.0) });
				foreach (string detail in change.Details)
				{
					// Mřížka, aby druhý řádek textu nezačínal pod odrážkou.
					Grid row = new Grid { ColumnDefinitions = new ColumnDefinitions("16,*") };
					TextBlock text = Line(detail);
					Grid.SetColumn(text, 1);
					row.Children.Add(Line("•"));
					row.Children.Add(text);
					News.Children.Add(row);
				}
			}
		}
		static TextBlock Line(string text)
		{
			return new TextBlock { Text = text, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
		}
	}

	private void Save()
	{
		List<EditorRule> list = (from g in Rules.Children.OfType<Grid>()
			select ((TextBox Extensions, TextBox Program))((TextBox, TextBox))g.Tag! into r
			select new EditorRule
			{
				Extensions = (r.Extensions.Text?.Trim() ?? ""),
				Program = (Program(r.Program) ?? "")
			} into r
			where r.Extensions != "" || r.Program != ""
			select r).ToList();
		if (list.Any((EditorRule r) => r.Extensions == "" || r.Program == ""))
		{
			Fail(L.T("U každé výjimky vyplň přípony i program."));
			return;
		}
		string? text = list.Select((EditorRule r) => r.Program).Append(Program(ViewerText)).Append(Program(EditorText))
			.OfType<string>()
			.Select(Environment.ExpandEnvironmentVariables)
			.FirstOrDefault((string p) => Path.IsPathRooted(p) && !File.Exists(p));
		if (text != null)
		{
			Fail(L.F($"Program {text} neexistuje."));
			return;
		}
		if (!SaveExplorer())
		{
			return;
		}
		Settings settings = _state.Settings;
		settings.Language = ((LanguageBox.SelectedIndex <= 0) ? "" : L.Available[LanguageBox.SelectedIndex - 1].Code);
		settings.Theme = _theme;
		settings.FontSize = (double)(FontBox.Value ?? 13m);
		settings.Shortcuts = Shortcuts.All.Where((CommandInfo c) => _shortcuts[c.Id] != c.Default).ToDictionary((CommandInfo c) => c.Id, (CommandInfo c) => _shortcuts[c.Id]);
		settings.Typing = (TypingMode)TypingBox.SelectedIndex;
		settings.ShowHidden = HiddenBox.IsChecked == true;
		settings.FolderSizes = FolderSizesBox.IsChecked == true;
		settings.CheckUpdates = UpdatesBox.IsChecked == true;
		SaveAutoUpdate();
		settings.CommanderSidebar = CommanderSidebarBox.IsChecked == true;
		settings.ExplorerSidebar = ExplorerSidebarBox.IsChecked == true;
		settings.ShowQuickAccess = QuickBox.IsChecked == true;
		settings.ShowComputer = ComputerBox.IsChecked == true;
		settings.ShowServers = ServersBox.IsChecked == true;
		settings.Viewer = Program(ViewerText);
		settings.Editor = Program(EditorText);
		settings.EditorRules = list;
		settings.TerminalScheme = SchemeId;
		Settings settings2 = settings;
		string terminalBack = Hex(BackPicker.Color);
		string terminalInk = Hex(InkPicker.Color);
		settings2.TerminalBack = terminalBack;
		settings.TerminalInk = terminalInk;
		settings.ShowCommandLine = CommandLineBox.IsChecked == true;
		settings.Shell = Shell.Available[ShellBox.SelectedIndex];
		settings.ConfirmCopy = ConfirmCopyBox.IsChecked == true;
		settings.ConfirmRecycle = ConfirmRecycleBox.IsChecked == true;
		_saved = true;
		_state.Save();
		L.Use(settings.Language);
		Close(true);
	}

	private void SaveAutoUpdate()
	{
		Settings settings = _state.Settings;
		bool wanted = AutoUpdateBox.IsChecked == true;
		TimeOnly time = AutoUpdateTime.SelectedTime is { } selected ? TimeOnly.FromTimeSpan(selected) : settings.AutoUpdateTime;
		if (wanted && (!settings.AutoUpdate || settings.AutoUpdateTime != time))
		{
			// Dnešní čas, který už minul, se nedohání.
			_state.Updates.SkipAutomatic(DateTime.Now);
		}
		settings.AutoUpdate = wanted;
		settings.AutoUpdateTime = time;
	}

	private bool SaveExplorer()
	{
		bool wanted = ExplorerBox.IsChecked == true;
		if (_explorer == null || _explorer.IsEnabled == wanted)
		{
			return true;
		}
		try
		{
			if (wanted)
			{
				_explorer.Enable();
			}
			else
			{
				_explorer.Disable();
			}
			ExplorerReplacement.NotifyShell();
			(Application.Current as App)?.UpdateWinE();
			return true;
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
		{
			Fail(L.F($"Výchozí správce souborů se nepovedlo změnit: {ex.Message}"));
			return false;
		}
	}

	private void Fail(string message)
	{
		Problem.Text = message;
		Problem.IsVisible = true;
	}
}
