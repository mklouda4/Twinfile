using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.MarkupExtensions.CompiledBindings;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;
using Twinfile.Core.Storage;
using Path = System.IO.Path;

namespace Twinfile.App.Views;

public partial class MainWindow : Window
{
	private sealed record FolderNode(string Path);

	private sealed record FileClip(Twinfile.Core.FileSystems.Location Source, IReadOnlyList<FileEntry> Entries, bool Cut);

	private readonly AppState _state;

	private readonly JobList _jobs = new JobList();

	private PanelView _active;

	private readonly List<string> _outside = new List<string>();

	private bool _restored;

	private bool _closeAnyway;

	private readonly List<DriveHeader> _drives = new List<DriveHeader>();

	/// <summary>Poprvé až chvíli po startu, ať ho nezdrží.</summary>
	private readonly DispatcherTimer _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10.0) };

	private readonly DispatcherTimer _autoUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1.0) };

	private readonly CancellationTokenSource _closed = new CancellationTokenSource();

	private readonly DispatcherTimer _driveTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromSeconds(30L)
	};

	private FileClip? _clip;

	private FileClip? _drag;

	public PanelView Active => _active;

	public PanelView Other
	{
		get
		{
			if (_active != Left)
			{
				return Left;
			}
			return Right;
		}
	}

	public JobList Jobs => _jobs;

	private bool IsExplorer => _state.Settings.Layout == LayoutMode.Explorer;

	private bool SidebarShown
	{
		get
		{
			if (!IsExplorer)
			{
				return _state.Settings.CommanderSidebar;
			}
			return _state.Settings.ExplorerSidebar;
		}
		set
		{
			if (IsExplorer)
			{
				_state.Settings.ExplorerSidebar = value;
			}
			else
			{
				_state.Settings.CommanderSidebar = value;
			}
		}
	}

	public MainWindow()
		: this(new AppState(Path.Combine(Path.GetTempPath(), "Twinfile-design")))
	{
	}

	public MainWindow(AppState state, string? startPath = null)
	{
		_state = state;
		InitializeComponent();
		_active = Left;
		Left.DataContext = new PanelVm(state)
		{
			IsActive = true
		};
		Right.DataContext = new PanelVm(state);
		JobsView.ItemsSource = _jobs.Running;
		foreach (PanelView panel in new[] { Left, Right })
		{
			panel.CommandTyped = (string text) =>
			{
				if (!CommandBar.IsInputVisible)
				{
					return false;
				}
				CommandBar.FocusInput();
				CommandBar.Input.Text += text;
				CommandBar.Input.CaretIndex = CommandBar.Input.Text.Length;
				return true;
			};
			panel.List.GotFocus += (object? _, FocusChangedEventArgs _) =>
			{
				Activate(panel);
			};
			panel.List.ContextMenu = new ContextMenu();
			panel.List.ContextMenu.Opening += (object? _, CancelEventArgs e) =>
			{
				bool systemMenuRequested = panel.List.SystemMenuRequested;
				panel.List.SystemMenuRequested = false;
				if (systemMenuRequested && CanUseWindowsShell(panel.Vm.Tab))
				{
					e.Cancel = true;
					ShowWindowsMenu(extended: true);
				}
				else
				{
					BuildContextMenu(panel);
				}
			};
			panel.EntryOpened += async (FileEntry e) =>
			{
				await GuardAsync(() => OpenAsync(panel, e));
			};
			panel.GitRequested += async () => await GuardAsync(() => ShowGitMenuAsync(panel));
			panel.PlacesRequested += (Control anchor) =>
			{
				ShowPlaces(panel, anchor);
			};
			panel.List.DragStarted += async (PointerPressedEventArgs e) =>
			{
				await GuardAsync(() => DragAsync(panel, e));
			};
			DragDrop.SetAllowDrop(panel, value: true);
			DragDrop.AddDragOverHandler(panel, (object? _, DragEventArgs e) =>
			{
				OnDragOver(panel, e);
			});
			DragDrop.AddDropHandler(panel, async (object? _, DragEventArgs e) =>
			{
				await GuardAsync(() => DropAsync(panel, e));
			});
		}
		Title = "Twinfile " + AppInfo.Version + (Environment.IsPrivilegedProcess ? " – " + L.T("Administrátor") : "");
		BuildKeyBar();
		LayoutButton.Click += (object? _, RoutedEventArgs _) =>
		{
			ToggleLayout();
		};
		CompareButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await GuardAsync(CompareFoldersAsync);
		};
		ContentButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await GuardAsync(CompareFilesAsync);
		};
		PackButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await GuardAsync(PackAsync);
		};
		ConnectButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await GuardAsync(NewConnectionAsync);
		};
		TerminalButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await GuardAsync(ToggleTerminalAsync);
		};
		Terminals.Height = state.Settings.TerminalHeight;
		Terminals.Directory = (IFileSystem fs) =>
		{
			return _active.Vm.Tab is { } tab && tab.FileSystem == fs ? tab.Location.Path : null;
		};
		Terminals.NewRequested += async () =>
		{
			await GuardAsync(() => OpenTerminalAsync());
		};
		Terminals.Hidden += () =>
		{
			_active.List.Focus();
		};
		CommandBar.TerminalRequested += NewTerminal;
		CommandBar.ScriptsButton.Click += (_, _) => ShowScriptsMenu(_active);
		CommandBar.Settings = state.Settings;
		CommandBar.Directory = () =>
		{
			return _active.Vm.Tab is { FileSystem: LocalFileSystem } tab ? tab.Location.Path : null;
		};
		CommandBar.DirectoryChangeRequested += (string path) => _active.Vm.Tab.GoAsync(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, path));
		CommandBar.Finished += async () =>
		{
			ShowCommandBar();
			await RefreshAsync();
		};
		CommandBar.Left += () =>
		{
			ShowCommandBar();
			_active.List.Focus();
		};
		foreach (PanelView view in new[] { Left, Right })
		{
			view.PlaceChanged += CommandBar.UpdatePrompt;
			view.Vm.TabClosed += (TabVm tab) => ReleaseServers(tab.Place.Server);
			view.DisconnectButton.Click += async (object? _, RoutedEventArgs _) =>
			{
				await GuardAsync(() => DisconnectTabAsync(view));
			};
		}
		SearchButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await GuardAsync(SearchAsync);
		};
		HiddenButton.IsChecked = state.Settings.ShowHidden;
		HiddenButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await SetHiddenAsync(HiddenButton.IsChecked == true);
		};
		SidebarButton.Click += (object? _, RoutedEventArgs _) =>
		{
			ToggleSidebar();
		};
		SettingsButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await GuardAsync(() => OpenSettingsAsync());
		};
		UpdateButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await GuardAsync(() => OpenSettingsAsync(news: true));
		};
		_updateTimer.Tick += async (object? _, EventArgs _) =>
		{
			_updateTimer.Interval = TimeSpan.FromHours(1.0);
			await CheckUpdatesAsync();
		};
		_updateTimer.Start();
		_autoUpdateTimer.Tick += async (object? _, EventArgs _) =>
		{
			// Dokud se stahuje, další pokus nezačne.
			_autoUpdateTimer.Stop();
			bool isFine = await UpdateAutomaticallyAsync();
			if (!_closed.IsCancellationRequested)
			{
				_autoUpdateTimer.Interval = isFine ? TimeSpan.FromMinutes(1.0) : TimeSpan.FromHours(1.0);
				_autoUpdateTimer.Start();
			}
		};
		_autoUpdateTimer.Start();
		ShowUpdate();
		FolderTree.Tapped += async (object? _, TappedEventArgs e) =>
		{
			Visual? visual = e.Source as Visual;
			if (((visual != null) ? visual.FindAncestorOfType<ToggleButton>(includeSelf: true) : null) == null)
			{
				TreeViewItem? node = ((visual != null) ? visual.FindAncestorOfType<TreeViewItem>(includeSelf: true) : null);
				if (node != null)
				{
					await GuardAsync(() => OpenNodeAsync(node));
				}
			}
		};
		_driveTimer.Tick += (object? _, EventArgs _) =>
		{
			RefreshDrives();
		};
		_driveTimer.Start();
		StartRemoteEdits();
		_jobs.Running.CollectionChanged += (object? _, NotifyCollectionChangedEventArgs e) =>
		{
			if (e.Action == NotifyCollectionChangedAction.Remove)
			{
				RefreshDrives();
				ReleaseServers();
			}
		};
		L.Changed += OnLanguageChanged;
		Closed += (object? _, EventArgs _) =>
		{
			_driveTimer.Stop();
			_updateTimer.Stop();
			_autoUpdateTimer.Stop();
			_closed.Cancel();
			_editTimer.Stop();
			L.Changed -= OnLanguageChanged;
			Terminals.CloseAll();
		};
		AddHandler(InputElement.KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
		ApplyTheme();
		ApplyLayout();
		Opened += async (object? _, EventArgs _) =>
		{
			Task[] buffer = new Task[2];
			buffer[0] = Left.Vm.RestoreAsync(state.Settings.LeftTabs);
			buffer[1] = Right.Vm.RestoreAsync(state.Settings.RightTabs);
			await Task.WhenAll(buffer);
			BuildTree();
			Left.List.Focus();
			_restored = true;
			if (startPath != null)
			{
				_outside.Insert(0, startPath);
			}
			await OpenWaitingAsync();
		};
		Closing += async (object? _, WindowClosingEventArgs e) =>
		{
			if (!_closeAnyway && NeedsCloseQuestion)
			{
				e.Cancel = true;
				if (await ConfirmCloseAsync())
				{
					_closeAnyway = true;
					Close();
				}
			}
			else
			{
				RememberSidebarWidth();
				state.Settings.TerminalHeight = Terminals.Height;
				state.Settings.LeftTabs = Left.Vm.SavedPaths;
				state.Settings.RightTabs = Right.Vm.SavedPaths;
				state.Save();
			}
		};
	}

	/// <summary>Volá další spuštění aplikace: ukáže okno a složku otevře v nové záložce aktivního panelu.</summary>
	public async void OpenFromOutside(string? path)
	{
		if (WindowState == WindowState.Minimized)
		{
			WindowState = WindowState.Normal;
		}
		base.Activate();
		if (path != null)
		{
			_outside.Add(path);
			await OpenWaitingAsync();
		}
	}

	private async Task OpenWaitingAsync()
	{
		// Před obnovením záložek se jen sbírá, jinak by se nová záložka ztratila pod obnovenou.
		while (_restored && _outside.Count > 0)
		{
			string path = _outside[0];
			_outside.RemoveAt(0);
			await _active.Vm.ShowAsync(path);
			_active.List.Focus();
		}
	}

	private void Activate(PanelView panel)
	{
		_active = panel;
		foreach (PanelView panelView in new[] { Left, Right })
		{
			panelView.Vm.IsActive = panelView == panel;
			panelView.List.IsActivePanel = panelView == panel;
			panelView.List.InvalidateVisual();
		}
		CommandBar.UpdatePrompt();
	}

	private void RememberSidebarWidth()
	{
		if (Sidebar.IsVisible && Sidebar.Bounds.Width > 60.0)
		{
			_state.Settings.SidebarWidth = Math.Round(Sidebar.Bounds.Width);
		}
	}

	public void ToggleSidebar()
	{
		RememberSidebarWidth();
		SidebarShown = !SidebarShown;
		_state.Save();
		ApplyLayout();
		_active.List.Focus();
	}

	public void ToggleLayout()
	{
		RememberSidebarWidth();
		_state.Settings.Layout = ((!IsExplorer) ? LayoutMode.Explorer : LayoutMode.Commander);
		_state.Save();
		ApplyLayout();
		_active.List.Focus();
	}

	private void ApplyLayout()
	{
		bool isExplorer = IsExplorer;
		if (isExplorer)
		{
			Activate(Left);
		}
		else
		{
			Activate(_active);
		}
		bool sidebarShown = SidebarShown;
		SidebarButton.IsChecked = sidebarShown;
		Border sidebar = Sidebar;
		bool isVisible = (SideSplitter.IsVisible = sidebarShown);
		sidebar.IsVisible = isVisible;
		PanelView right = Right;
		isVisible = (PanelSplitter.IsVisible = !isExplorer);
		right.IsVisible = isVisible;
		KeyBar.IsVisible = !isExplorer;
		ShowCommandBar();
		ColumnDefinitions columnDefinitions = Body.ColumnDefinitions;
		columnDefinitions[0].Width = new GridLength(sidebarShown ? _state.Settings.SidebarWidth : 0.0);
		columnDefinitions[1].Width = new GridLength(sidebarShown ? 6 : 0);
		columnDefinitions[2].Width = new GridLength(1.0, GridUnitType.Star);
		columnDefinitions[3].Width = new GridLength((!isExplorer) ? 6 : 0);
		columnDefinitions[4].Width = (isExplorer ? new GridLength(0.0) : new GridLength(1.0, GridUnitType.Star));
		UpdateTips();
		Button compareButton = CompareButton;
		isVisible = (ContentButton.IsVisible = !isExplorer);
		compareButton.IsVisible = isVisible;
		foreach (PanelView panel in new[] { Left, Right })
		{
			panel.List.SelectionFollowsCursor = isExplorer;
			panel.List.InvalidateVisual();
		}
		CommandBar.UpdatePrompt();
		RefreshDrives();
	}

	private void ApplyTheme()
	{
		RowCanvas.FontSizeSetting = _state.Settings.FontSize;
		ColorTheme.Apply(_state.Settings.Theme);
		TerminalScheme.Apply(_state.Settings);
	}

	private async Task SetHiddenAsync(bool show)
	{
		_state.Settings.ShowHidden = show;
		HiddenButton.IsChecked = show;
		_state.Save();
		await RefreshAsync();
	}

	private void UpdateTips()
	{
		foreach ((Control element, string id) in new (Control, string)[]
		{
			(SidebarButton, "sidebar"),
			(LayoutButton, "layout"),
			(SearchButton, "search"),
			(CompareButton, "compareFolders"),
			(ContentButton, "compareFiles"),
			(PackButton, "pack"),
			(TerminalButton, "terminal"),
			(CommandBar.ScriptsButton, "scripts"),
			(ConnectButton, "connect"),
			(Left.DisconnectButton, "disconnect"),
			(Right.DisconnectButton, "disconnect"),
			(HiddenButton, "hidden"),
			(SettingsButton, "settings")
		})
		{
			ToolTip.SetTip(element, _state.Shortcuts.Tip(id));
			AutomationProperties.SetName(element, _state.Shortcuts.Tip(id));
		}
	}

	private void OnLanguageChanged()
	{
		ShowUpdate();
		BuildKeyBar();
		BuildTree();
		ApplyLayout();
		CommandBar.UpdatePrompt();
		foreach (TabVm item in Left.Vm.Tabs.Concat(Right.Vm.Tabs))
		{
			item.LanguageChanged();
		}
	}

	private bool NeedsCloseQuestion => _jobs.Running.Count > 0 || CommandBar.IsRunning || _edits.Any((RemoteEdit edit) => edit.HasUnsaved);

	/// <summary>Zeptá se na rozdělanou práci. False znamená, že okno má zůstat.</summary>
	private async Task<bool> ConfirmCloseAsync()
	{
		if (_jobs.Running.Count > 0 || CommandBar.IsRunning)
		{
			if (!await Dialogs.ConfirmAsync(this, L.T("Ještě se pracuje"), L.T("Zavřením se rozpracované úlohy přeruší."), L.T("Přesto zavřít")))
			{
				return false;
			}
			foreach (JobVm item in _jobs.Running.ToList())
			{
				item.CancelCommand.Execute(null);
			}
			CommandBar.Stop();
		}
		return !_edits.Any((RemoteEdit edit) => edit.HasUnsaved) || await FinishEditsAsync();
	}

	private async Task CheckUpdatesAsync()
	{
		if (!_state.Settings.CheckUpdates || !_state.Updates.IsDue(DateTime.UtcNow))
		{
			return;
		}
		try
		{
			await _state.Updates.CheckAsync();
			ShowUpdate();
		}
		catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or UnauthorizedAccessException)
		{
			// Bez připojení se to za hodinu zkusí znovu, uživatele to nemá rušit.
		}
	}

	/// <summary>Nikdo u počítače není a zavřením se nic neztratí, ani otevřené okno, terminál nebo soubor ze serveru v editoru.</summary>
	private bool CanCloseUnattended => WindowsShell.IdleTime >= TimeSpan.FromMinutes(5.0) && !NeedsCloseQuestion
		&& OwnedWindows.Count == 0 && Terminals.SessionCount == 0 && _edits.Count == 0;

	/// <summary>Vrátí false, když se to nepovedlo a má se to zkusit až za delší dobu.</summary>
	private async Task<bool> UpdateAutomaticallyAsync()
	{
		Settings settings = _state.Settings;
		if (!settings.CheckUpdates || !settings.AutoUpdate || !_state.Updates.IsAutomaticDue(DateTime.Now, settings.AutoUpdateTime)
			|| !Updates.CanInstall || !CanCloseUnattended)
		{
			return true;
		}
		try
		{
			await _state.Updates.CheckAsync(_closed.Token);
			ShowUpdate();
			if (_state.Updates.Available is not { } update)
			{
				_state.Updates.SkipAutomatic(DateTime.Now);
				return true;
			}
			string setup;
			try
			{
				setup = await _state.Updates.DownloadAsync(update, null, _closed.Token);
			}
			catch (IOException)
			{
				// Vadný soubor by se jinak stahoval každou hodinu znovu.
				_state.Updates.SkipAutomatic(DateTime.Now);
				throw;
			}
			// Uživatel se mezitím mohl vrátit nebo to vypnout.
			if (settings.CheckUpdates && settings.AutoUpdate && CanCloseUnattended)
			{
				// Už teď, aby se nepovedená instalace po spuštění neopakovala dokola.
				_state.Updates.SkipAutomatic(DateTime.Now);
				await InstallUpdateAsync(update, setup);
			}
			return true;
		}
		catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or Win32Exception)
		{
			// Uživatel u toho není, tlačítko s novou verzí mu zůstane.
			return false;
		}
	}

	private void ShowUpdate()
	{
		Update? update = _state.Settings.CheckUpdates ? _state.Updates.Available : null;
		UpdateButton.IsVisible = update != null;
		UpdateButton.Content = update == null ? null : L.F($"Nová verze {update.Version}");
	}

	private async Task InstallUpdateAsync(Update update, string setup)
	{
		if (NeedsCloseQuestion && !await ConfirmCloseAsync())
		{
			return;
		}
		// Nejdřív spustit: když to Windows zakáže, okno zůstane a chybu ukáže.
		await Updates.InstallAsync(update, setup);
		_closeAnyway = true;
		Close();
	}

	private async Task OpenSettingsAsync(bool news = false)
	{
		RememberSidebarWidth();
		SettingsWindow window = new SettingsWindow(_state);
		if (news)
		{
			window.SelectNews();
		}
		bool saved = await window.ShowDialog<bool>(this);
		ShowUpdate();
		if (window.Downloaded is { } downloaded)
		{
			await InstallUpdateAsync(downloaded.Update, downloaded.Setup);
			return;
		}
		if (saved)
		{
			ApplyTheme();
			ApplyLayout();
			BuildTree();
			BuildKeyBar();
			HiddenButton.IsChecked = _state.Settings.ShowHidden;
			await RefreshAsync();
		}
	}

	private void BuildKeyBar()
	{
		KeyBar.Children.Clear();
		foreach (string id in new[] { "rename", "view", "edit", "copy", "move", "newFolder", "delete" })
		{
			string text = L.T(Shortcuts.All.First((CommandInfo c) => c.Id == id).Name);
			string keys = Shortcuts.Display(_state.Shortcuts.Get(id));
			Button button = new Button
			{
				Classes = { "fkey" },
				Content = keys == "" ? text : keys + "  " + text
			};
			button.Click += async (object? _, RoutedEventArgs _) =>
			{
				Func<Task>? func = Command(id);
				if (func != null)
				{
					await GuardAsync(func);
				}
			};
			KeyBar.Children.Add(button);
		}
	}

	private void BuildTree()
	{
		Settings settings = _state.Settings;
		HashSet<string> collapsed = (from g in FolderTree.Items.OfType<TreeViewItem>()
			where !g.IsExpanded
			select (string)g.Tag!).ToHashSet();
		FolderTree.Items.Clear();
		if (settings.ShowQuickAccess)
		{
			TreeViewItem treeViewItem = Group("quick", L.T("Rychlý přístup"));
			foreach ((string name, string path) in QuickPlaces())
			{
				TreeViewItem treeViewItem2 = Node(name, path);
				if (settings.Pinned.Contains(path))
				{
					AddMenu(treeViewItem2, (L.T("Odepnout z rychlého přístupu"), Do(() =>
					{
						SetPinned(path, pinned: false);
					})));
				}
				treeViewItem.Items.Add(treeViewItem2);
			}
			AddMenu(treeViewItem, (L.T("Nová sekce…"), () => NewSectionAsync(null)));
		}
		foreach (SidebarSection section in settings.Sections)
		{
			TreeViewItem treeViewItem3 = Group("section:" + section.Name, section.Name);
			AddMenu(treeViewItem3, (L.T("Nová sekce…"), () => NewSectionAsync(null)), (L.T("Přejmenovat sekci…"), () => RenameSectionAsync(section)), (L.T("Posunout nahoru"), Do(() =>
			{
				MoveSection(section, -1);
			})), (L.T("Posunout dolů"), Do(() =>
			{
				MoveSection(section, 1);
			})), (L.T("Odebrat sekci"), () => RemoveSectionAsync(section)));
			foreach (string path2 in section.Folders)
			{
				string fileName = Path.GetFileName(path2);
				TreeViewItem treeViewItem4 = Node(fileName != "" ? fileName : path2, path2);
				AddMenu(treeViewItem4, (L.T("Odebrat ze sekce"), Do(() =>
				{
					section.Folders.Remove(path2);
					SaveSidebar();
				})));
				treeViewItem3.Items.Add(treeViewItem4);
			}
		}
		if (settings.ShowComputer)
		{
			TreeViewItem treeViewItem5 = Group("computer", L.T("Tento počítač"));
			_drives.Clear();
			foreach ((string name, string path) in Drives())
			{
				TreeViewItem treeViewItem6 = Node(name, path);
				DriveHeader header = new DriveHeader(name, path);
				treeViewItem6.Header = header;
				ToolTip.SetTip(treeViewItem6, null);
				_drives.Add(header);
				treeViewItem5.Items.Add(treeViewItem6);
			}
			RefreshDrives();
		}
		if (!settings.ShowServers)
		{
			return;
		}
		TreeViewItem treeViewItem7 = Group("servers", L.T("Servery"));
		foreach (ConnectionProfile c in settings.Connections)
		{
			TreeViewItem treeViewItem8 = new TreeViewItem
			{
				Header = c.Name,
				Tag = c,
				FontWeight = FontWeight.Normal
			};
			AddMenu(treeViewItem8, (L.T("Připojit"), () => ConnectAsync(_active, c, null)), (L.T("Odpojit"), () => DisconnectAsync(c)), (L.T("Upravit…"), () => EditConnectionAsync(c)), (L.T("Odebrat"), () => RemoveConnectionAsync(c)));
			MenuItem disconnect = (MenuItem)treeViewItem8.ContextMenu!.Items[1]!;
			treeViewItem8.ContextMenu.Opening += (_, _) => disconnect.IsVisible = _state.IsConnected(c);
			treeViewItem7.Items.Add(treeViewItem8);
		}
		treeViewItem7.Items.Add(new TreeViewItem
		{
			Header = L.T("Nové připojení…"),
			Tag = "connect",
			FontWeight = FontWeight.Normal
		});
		TreeViewItem Group(string id, string name)
		{
			TreeViewItem treeViewItem9 = new TreeViewItem
			{
				Header = name,
				Tag = id,
				IsExpanded = !collapsed.Contains(id),
				FontWeight = FontWeight.DemiBold
			};
			FolderTree.Items.Add(treeViewItem9);
			return treeViewItem9;
		}
	}

	private void AddMenu(TreeViewItem node, params (string Text, Func<Task> Action)[] items)
	{
		ContextMenu contextMenu = new ContextMenu();
		for (int i = 0; i < items.Length; i++)
		{
			(string, Func<Task>) tuple = items[i];
			string item = tuple.Item1;
			Func<Task> action = tuple.Item2;
			MenuItem menuItem = new MenuItem
			{
				Header = item
			};
			menuItem.Click += async (object? _, RoutedEventArgs _) =>
			{
				await GuardAsync(action);
			};
			contextMenu.Items.Add(menuItem);
		}
		node.ContextRequested += (object? _, ContextRequestedEventArgs e) =>
		{
			if ((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true) != node)
			{
				e.Handled = true;
			}
		};
		node.ContextMenu = contextMenu;
	}

	private void SaveSidebar()
	{
		_state.Save();
		BuildTree();
	}

	private async Task<string?> AskSectionNameAsync(string title, string value, string action)
	{
		string? name = (await Dialogs.PromptAsync(this, title, L.T("Název sekce"), value, action))?.Trim();
		if (name == null || name == value)
		{
			return null;
		}
		if (_state.Settings.Sections.Any((SidebarSection x) => x.Name == name))
		{
			throw new IOException(L.F($"„{name}“ už existuje."));
		}
		return name;
	}

	internal async Task NewSectionAsync(string? folder)
	{
		string? name = await AskSectionNameAsync(L.T("Nová sekce"), "", L.T("Vytvořit"));
		if (name != null)
		{
			_state.Settings.Sections.Add(new SidebarSection
			{
				Name = name,
				Folders = folder == null ? [] : [folder]
			});
			SaveSidebar();
			if (!SidebarShown)
			{
				ToggleSidebar();
			}
		}
	}

	private async Task RenameSectionAsync(SidebarSection section)
	{
		string? name = await AskSectionNameAsync(L.T("Přejmenovat sekci"), section.Name, L.T("Přejmenovat"));
		if (name != null)
		{
			section.Name = name;
			SaveSidebar();
		}
	}

	private void MoveSection(SidebarSection section, int step)
	{
		List<SidebarSection> sections = _state.Settings.Sections;
		int index = sections.IndexOf(section) + step;
		if (index >= 0 && index < sections.Count)
		{
			sections.Remove(section);
			sections.Insert(index, section);
			SaveSidebar();
		}
	}

	private async Task RemoveSectionAsync(SidebarSection section)
	{
		if (section.Folders.Count == 0 || await Dialogs.ConfirmAsync(this, L.T("Odebrat sekci"), L.F($"Odebrat sekci „{section.Name}“? Složky na disku zůstanou."), L.T("Odebrat")))
		{
			_state.Settings.Sections.Remove(section);
			SaveSidebar();
		}
	}

	private void RefreshDrives()
	{
		if (!Sidebar.IsVisible)
		{
			return;
		}
		foreach (DriveHeader drive in _drives)
		{
			_ = drive.RefreshAsync();
		}
	}

	private async Task OpenNodeAsync(TreeViewItem node)
	{
		object? tag = node.Tag;
		if (tag is FolderNode folderNode)
		{
			await _active.Vm.Tab.GoAsync(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, folderNode.Path));
		}
		else
		{
			if (!(tag is ConnectionProfile profile))
			{
				if (tag is "connect")
				{
					await NewConnectionAsync();
				}
				else
				{
					node.IsExpanded = !node.IsExpanded;
				}
				return;
			}
			await ConnectAsync(_active, profile, null);
		}
		_active.List.Focus();
	}

	internal void SetPinned(string path, bool pinned)
	{
		_state.Settings.Pinned.Remove(path);
		if (pinned)
		{
			_state.Settings.Pinned.Add(path);
		}
		_state.Save();
		BuildTree();
	}

	private static TreeViewItem Node(string name, string path)
	{
		TreeViewItem node = new TreeViewItem
		{
			Header = name,
			Tag = new FolderNode(path),
			FontWeight = FontWeight.Normal
		};
		ToolTip.SetTip(node, path);
		bool loaded = false;
		node.Items.Add(new TreeViewItem
		{
			Header = "…"
		});
		node.PropertyChanged += async (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if ((e.Property != TreeViewItem.IsExpandedProperty || !node.IsExpanded) | loaded)
			{
				return;
			}
			loaded = true;
			IReadOnlyList<FileEntry> source;
			try
			{
				source = await LocalFileSystem.Instance.ListAsync(path);
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
			{
				source = Array.Empty<FileEntry>();
			}
			node.Items.Clear();
			foreach (FileEntry item in source.Where((FileEntry c) => c.IsDirectory && !c.IsHidden).OrderBy((FileEntry c) => c.Name, StringComparer.Create(Format.Culture, ignoreCase: true)))
			{
				node.Items.Add(Node(item.Name, item.Path));
			}
		};
		return node;
	}

	private IEnumerable<(string Name, string Path)> QuickPlaces()
	{
		(string, Environment.SpecialFolder)[] standard =
		[
			(L.T("Domů"), Environment.SpecialFolder.UserProfile),
			(L.T("Plocha"), Environment.SpecialFolder.DesktopDirectory),
			(L.T("Dokumenty"), Environment.SpecialFolder.Personal),
			(L.T("Obrázky"), Environment.SpecialFolder.MyPictures)
		];
		HashSet<string> seen = new HashSet<string>();
		foreach ((string name, Environment.SpecialFolder folder) in standard)
		{
			string path = Environment.GetFolderPath(folder);
			if (path != "" && seen.Add(path))
			{
				yield return (name, path);
			}
		}
		string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
		if (Directory.Exists(downloads) && seen.Add(downloads))
		{
			yield return (Name: L.T("Stažené"), Path: downloads);
		}
		foreach (string pinned in _state.Settings.Pinned)
		{
			if (seen.Add(pinned))
			{
				string fileName = Path.GetFileName(pinned);
				yield return (fileName != "" ? fileName : pinned, pinned);
			}
		}
	}

	private static IEnumerable<(string Name, string Path)> Drives()
	{
		if (!OperatingSystem.IsWindows())
		{
			return new (string, string)[] { (L.T("Kořen /"), "/") };
		}
		return from d in Environment.GetLogicalDrives()
			select (L.F($"Disk {d.TrimEnd('\\')}"), d: d);
	}

	private async void OnShortcut(object? sender, KeyEventArgs e)
	{
		if (Terminals.IsKeyboardFocusWithin && _state.Shortcuts.Find(ShortcutScope.Main, e.Key, e.KeyModifiers) != "terminal")
		{
			return;
		}
		if (FolderTree.IsKeyboardFocusWithin && FolderTree.SelectedItem is TreeViewItem node)
		{
			if (e.Key is Key.Delete or Key.F2 && node.Tag is ConnectionProfile profile)
			{
				e.Handled = true;
				await GuardAsync(() => e.Key == Key.F2 ? EditConnectionAsync(profile) : RemoveConnectionAsync(profile));
				return;
			}
			if (e.Key == Key.Return)
			{
				e.Handled = true;
				await GuardAsync(() => OpenNodeAsync(node));
				return;
			}
		}
		bool typing = e.Source is TextBox;
		Func<Task>? func = Shortcut(e.Key, e.KeyModifiers, typing);
		if (func != null)
		{
			e.Handled = true;
			await GuardAsync(func);
		}
	}

	private static Func<Task> Do(Action action)
	{
		return () =>
		{
			action();
			return Task.CompletedTask;
		};
	}

	private Func<Task>? Command(string id)
	{
		PanelView panel = _active;
		TabVm tab = panel.Vm.Tab;
		if (tab == null)
		{
			return null;
		}
		if (IsExplorer && id == "copy")
		{
			return RefreshAsync;
		}
		// V Exploreru není druhý panel.
		if (IsExplorer && id is "move" or "placesRight" or "compareFolders" or "compareFiles" or "swap")
		{
			return null;
		}
		switch (id)
		{
		case "rename":
			return RenameAsync;
		case "view":
			return ViewAsync;
		case "edit":
			return EditAsync;
		case "copy":
			return () => CopyToOtherAsync(move: false);
		case "move":
			return () => CopyToOtherAsync(move: true);
		case "newFolder":
			return NewFolderAsync;
		case "delete":
			return () => DeleteAsync(permanent: false);
		case "properties":
			return PropertiesAsync;
		case "filter":
			return Do(panel.OpenFilter);
		case "search":
			return SearchAsync;
		case "compareFolders":
			return CompareFoldersAsync;
		case "compareFiles":
			return CompareFilesAsync;
		case "pack":
			return PackAsync;
		case "connect":
			return NewConnectionAsync;
		case "disconnect":
			return () => DisconnectTabAsync(panel);
		case "placesLeft":
			return Do(Left.OpenPlaces);
		case "placesRight":
			return Do(Right.OpenPlaces);
		case "back":
			return tab.BackAsync;
		case "forward":
			return tab.ForwardAsync;
		case "up":
			return tab.UpAsync;
		case "address":
			return Do(panel.FocusAddress);
		case "newTab":
			return () => panel.Vm.AddTabAsync(tab.Place);
		case "closeTab":
			return Do(() =>
			{
				panel.Vm.CloseTab(tab);
			});
		case "nextTab":
			return Do(() =>
			{
				panel.Vm.CycleTab(1);
			});
		case "previousTab":
			return Do(() =>
			{
				panel.Vm.CycleTab(-1);
			});
		case "swap":
			return SwapAsync;
		case "refresh":
			return RefreshAsync;
		case "hidden":
			return () => SetHiddenAsync(!_state.Settings.ShowHidden);
		case "sidebar":
			return Do(ToggleSidebar);
		case "layout":
			return Do(ToggleLayout);
		case "settings":
			return () => OpenSettingsAsync();
		case "terminal":
			return ToggleTerminalAsync;
		case "git":
			return () => ShowGitMenuAsync(_active);
		case "scripts":
			return Do(() => ShowScriptsMenu(_active));
		case "terminalWindow":
			return OpenTerminalWindowAsync;
		case "commandLine":
			if (CommandBar.IsInputVisible)
			{
				return Do(CommandBar.FocusInput);
			}
			break;
		case "insertName":
		{
			if (!CommandBar.IsInputVisible)
			{
				break;
			}
			FileEntry? current = tab.Current;
			if (current is not null)
			{
				return Do(() =>
				{
					CommandBar.Insert(current.Name);
				});
			}
			break;
		}
		}
		return null;
	}

	private Func<Task>? Shortcut(Key key, KeyModifiers mods, bool typing)
	{
		PanelView panel = _active;
		TabVm tab = panel.Vm.Tab;
		if (tab == null)
		{
			return null;
		}
		string? command = _state.Shortcuts.Find(ShortcutScope.Main, key, mods);
		if (command != null)
		{
			return Command(command);
		}
		if (typing || !panel.List.IsFocused)
		{
			return null;
		}
		if (mods == KeyModifiers.None && panel.HandleQuickSearchKey(key))
		{
			return () => Task.CompletedTask;
		}
		switch (mods)
		{
		case KeyModifiers.None:
			switch (key)
			{
			case Key.Tab:
				if (!IsExplorer)
				{
					return Do(() =>
					{
						Other.List.Focus();
					});
				}
				break;
			case Key.Return:
			{
				FileEntry? current = tab.Current;
				if (current is not null)
				{
					return () => OpenAsync(panel, current);
				}
				break;
			}
			case Key.Back:
				return tab.UpAsync;
			case Key.Delete:
				return () => DeleteAsync(permanent: false);
			case Key.Escape:
				return Do(() =>
				{
					if (!panel.ClearFilter())
					{
						tab.Selected.Clear();
						tab.SelectionChanged();
					}
				});
			}
			break;
		case KeyModifiers.Shift:
			if (key != Key.Delete)
			{
				break;
			}
			return () => DeleteAsync(permanent: true);
		case KeyModifiers.Control:
			switch (key)
			{
			case Key.C:
				return () => ClipboardCopyAsync(cut: false);
			case Key.X:
				return () => ClipboardCopyAsync(cut: true);
			case Key.V:
				return ClipboardPasteAsync;
			}
			break;
		}
		return null;
	}

	private async Task GuardAsync(Func<Task> action)
	{
		try
		{
			await action();
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			await Dialogs.MessageAsync(this, L.T("Nepovedlo se"), ex.Message);
		}
	}

	private async Task RefreshAsync()
	{
		foreach (PanelView panel in new[] { Left, Right })
		{
			// Před obnovením záložek ještě žádná není.
			if (panel.IsVisible && panel.Vm.Tab is { } tab)
			{
				await tab.RefreshAsync();
			}
		}
	}

	private static void RequireWritable(IFileSystem fs)
	{
		if (!fs.CanWrite)
		{
			throw new NotSupportedException(L.F($"{fs.DisplayName} je jen pro čtení."));
		}
	}

	private async Task OpenAsync(PanelView panel, FileEntry entry)
	{
		TabVm tab = panel.Vm.Tab;
		if (entry.IsDirectory)
		{
			await tab.GoAsync(tab.Location with
			{
				Path = entry.Path
			});
		}
		else if (Archives.TryOpen(entry.Name) != null)
		{
			bool local = tab.FileSystem is LocalFileSystem;
			string path = await DownloadAsync(tab.FileSystem, entry);
			IFileSystem archive = _state.OpenArchive(path)!;
			// Archiv ze serveru je jen stažená kopie, změny by se do něj nedostaly.
			await tab.GoAsync(new Place(new Twinfile.Core.FileSystems.Location(local ? archive : new ReadOnlyFileSystem(archive), "/"), tab.Place, entry.Name));
		}
		else
		{
			string text = await DownloadAsync(tab.FileSystem, entry);
			Process.Start(new ProcessStartInfo(text)
			{
				UseShellExecute = true,
				WorkingDirectory = Path.GetDirectoryName(text)
			})?.Dispose();
		}
	}

	private async Task<string> DownloadAsync(IFileSystem fs, FileEntry entry)
	{
		if (fs is LocalFileSystem)
		{
			return entry.Path;
		}
		string path = "";
		if ((await _jobs.RunAsync(L.F($"Stahuji {entry.Name}"), async (JobVm job) =>
		{
			path = await _state.MaterializeAsync(fs, entry, job.Token);
			return new OperationResult(1, 0, Array.Empty<OperationError>());
		}, fs)) is not null)
		{
			return path;
		}
		throw new OperationCanceledException();
	}

	private async Task ViewAsync()
	{
		TabVm tab = _active.Vm.Tab;
		FileEntry? current = tab.Current;
		if (current is not null && !current.IsDirectory)
		{
			await ViewFileAsync(tab.FileSystem, current);
		}
	}

	private async Task ViewFileAsync(IFileSystem fs, FileEntry entry)
	{
		string path = await DownloadAsync(fs, entry);
		if (string.IsNullOrWhiteSpace(_state.Settings.Viewer))
		{
			new ViewerWindow(path, entry.Name).Show(this);
		}
		else
		{
			StartProgram(_state.Settings.Viewer, path);
		}
	}

	private static void StartProgram(string program, string file)
	{
		program = Environment.ExpandEnvironmentVariables(program.Trim().Trim('"'));
		try
		{
			Process.Start(new ProcessStartInfo(program)
			{
				ArgumentList = { file }
			})?.Dispose();
		}
		catch (Win32Exception ex)
		{
			throw new IOException(L.F($"Program {program} nejde spustit: {ex.Message}\nJiný nastavíš v Nastavení."), ex);
		}
	}

	private async Task EditAsync()
	{
		TabVm tab = _active.Vm.Tab;
		FileEntry? entry = tab.Current;
		if (entry is not null && !entry.IsDirectory)
		{
			if (tab.FileSystem is LocalFileSystem)
			{
				OpenInEditor(entry.Path);
			}
			else
			{
				await EditRemoteAsync(tab.FileSystem, entry);
			}
		}
	}

	private void OpenInEditor(string path)
	{
		string? editor = _state.Settings.EditorFor(Path.GetFileName(path)) ?? (OperatingSystem.IsWindows() ? "notepad.exe" : null);
		if (editor == null)
		{
			Process.Start(new ProcessStartInfo(path)
			{
				UseShellExecute = true
			})?.Dispose();
		}
		else
		{
			StartProgram(editor, path);
		}
	}

	private Task CopyToOtherAsync(bool move)
	{
		TabVm tab = _active.Vm.Tab;
		return TransferAsync(tab.Location, tab.Targets, Other.Vm.Tab.Location, move, _state.Settings.ConfirmCopy);
	}

	private async Task TransferAsync(Twinfile.Core.FileSystems.Location from, IReadOnlyList<FileEntry> entries, Twinfile.Core.FileSystems.Location to, bool move, bool confirm)
	{
		if (entries.Count == 0)
		{
			return;
		}
		RequireWritable(to.FileSystem);
		if (move)
		{
			RequireWritable(from.FileSystem);
		}
		string what = ((entries.Count == 1) ? ("„" + entries[0].Name + "“") : Format.Items(entries.Count));
		string target = ((to.FileSystem is LocalFileSystem) ? to.Path : (to.FileSystem.DisplayName + ":" + to.Path));
		// Přesun do stejné složky nic nedělá, kopie dostane nové jméno.
		bool duplicate = !move && CopyEngine.AnyInPlace(from, entries, to);
		if (duplicate)
		{
			if (!await Dialogs.ConfirmAsync(this, L.T("Kopírovat"), L.F($"Kopírovat {what} do stejné složky?") + "\n" + L.T("Kopie dostane nové jméno, původní zůstane beze změny."), L.T("Vytvořit kopii")))
			{
				return;
			}
		}
		else if (confirm && !await Dialogs.ConfirmAsync(this, move ? L.T("Přesunout") : L.T("Kopírovat"), move ? L.F($"Přesunout {what} do\n{target}") : L.F($"Kopírovat {what} do\n{target}"), move ? L.T("Přesunout") : L.T("Kopírovat")))
		{
			return;
		}
		OperationResult? result = await RunCopyAsync(move ? L.F($"Přesouvám {what} → {target}") : L.F($"Kopíruji {what} → {target}"), async (CopyEngine engine, JobVm job) => await engine.RunAsync(duplicate ? await CopyEngine.DuplicatesAsync(from, entries, to, job.Token) : CopyEngine.Items(from, entries, to), move, job, job.Token), from.FileSystem, to.FileSystem);
		if (move && result is { Errors.Count: 0, Skipped: 0 })
		{
			foreach (FileEntry entry in entries)
			{
				if (_state.Tags.Get(from.FileSystem, entry.Path) is { } tag)
				{
					_state.Tags.Set(from.FileSystem, [entry.Path], null);
					_state.Tags.Set(to.FileSystem, [to.Child(entry.Name).Path], tag);
				}
			}
		}
		ClearSelection();
		await RefreshAsync();
		await ShowErrorsAsync(result);
	}

	private void ClearSelection()
	{
		if (!IsExplorer)
		{
			TabVm tab = _active.Vm.Tab;
			tab.Selected.Clear();
			tab.SelectionChanged();
		}
	}

	private Task<OperationResult?> RunCopyAsync(string title, Func<CopyEngine, JobVm, Task<OperationResult>> run, params IReadOnlyList<IFileSystem> uses)
	{
		CopyEngine engine = new CopyEngine((FileEntry source, FileEntry target, CancellationToken _) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => Dialogs.ConflictAsync(this, source, target)));
		return _jobs.RunAsync(title, (JobVm job) => run(engine, job), uses);
	}

	private async Task ShowErrorsAsync(OperationResult? result)
	{
		if (result is not null && result.Errors.Count != 0)
		{
			IEnumerable<string> values = from e in result.Errors.Take(200)
				select e.Path + "\n    " + e.Message;
			await Dialogs.MessageAsync(this, L.F($"Hotovo, počet chyb: {result.Errors.Count}"), string.Join("\n", values));
		}
	}

	private async Task DeleteAsync(bool permanent)
	{
		TabVm tab = _active.Vm.Tab;
		IReadOnlyList<FileEntry> entries = tab.Targets;
		if (entries.Count == 0)
		{
			return;
		}
		RequireWritable(tab.FileSystem);
		bool recycle = !permanent && RecycleBin.IsAvailable(tab.Location);
		string what = ((entries.Count == 1) ? ("„" + entries[0].Name + "“") : Format.Items(entries.Count));
		string question = recycle ? L.F($"Přesunout {what} do koše?") : L.F($"Smazat {what} natrvalo? Tohle nejde vrátit.");
		bool ask = !recycle || _state.Settings.ConfirmRecycle;
		if (ask && !await Dialogs.ConfirmAsync(this, L.T("Smazat"), question, recycle ? L.T("Do koše") : L.T("Smazat natrvalo")))
		{
			return;
		}
		IFileSystem fs = tab.FileSystem;
		string? next = TabVm.NextAfter(tab.Rows, tab.Cursor, entries)?.Name;
		OperationResult? result = await _jobs.RunAsync(L.F($"Mažu {what}"), async (JobVm job) =>
		{
			if (recycle)
			{
				await RecycleBin.SendAsync(entries.Select((FileEntry fileEntry) => fileEntry.Path).ToList());
				return new OperationResult(entries.Count, 0, Array.Empty<OperationError>());
			}
			List<OperationError> errors = new List<OperationError>();
			await using IWriteBatch batch = await fs.BeginBatchAsync(job.Token);
			foreach (FileEntry e in entries)
			{
				job.Token.ThrowIfCancellationRequested();
				try
				{
					await fs.DeleteAsync(e, job.Token);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					errors.Add(new OperationError(e.Path, ex.Message));
				}
			}
			await batch.CommitAsync(job.Token);
			return new OperationResult(entries.Count - errors.Count, 0, errors);
		}, fs);
		await tab.ReloadAsync(next);
		await RefreshAsync();
		await ShowErrorsAsync(result);
	}

	private async Task RenameAsync()
	{
		TabVm tab = _active.Vm.Tab;
		FileEntry? entry = tab.Current;
		if (entry is null)
		{
			return;
		}
		RequireWritable(tab.FileSystem);
		string? name = await Dialogs.PromptAsync(this, L.T("Přejmenovat"), L.T("Nové jméno"), entry.Name, L.T("Přejmenovat"), !entry.IsDirectory);
		if (name != null && !(name == entry.Name))
		{
			CopyEngine.CheckName(tab.FileSystem, name);
			string path = tab.Location.Child(name).Path;
			await Task.Run(() => tab.FileSystem.RenameAsync(entry, path));
			_state.Tags.Renamed(tab.FileSystem, entry.Path, path);
			await tab.ReloadAsync(name);
		}
	}

	private async Task NewFolderAsync()
	{
		TabVm tab = _active.Vm.Tab;
		RequireWritable(tab.FileSystem);
		string? name = await Dialogs.PromptAsync(this, L.T("Nová složka"), L.T("Jméno složky"), L.T("Nová složka"), L.T("Vytvořit"));
		if (name != null)
		{
			CopyEngine.CheckName(tab.FileSystem, name);
			string path = tab.Location.Child(name).Path;
			if ((await tab.FileSystem.FindAsync(path)) is not null)
			{
				throw new IOException(L.F($"„{name}“ už existuje."));
			}
			await tab.FileSystem.CreateDirectoryAsync(path);
			await tab.ReloadAsync(name);
		}
	}

	private async Task PackAsync()
	{
		TabVm tab = _active.Vm.Tab;
		IReadOnlyList<FileEntry> entries = tab.Targets;
		if (entries.Count == 0)
		{
			return;
		}
		TabVm? target = (IsExplorer ? tab : Other.Vm.Tab);
		if (!(target.FileSystem is LocalFileSystem))
		{
			throw new NotSupportedException(L.T("ZIP jde vytvořit jen ve složce na disku."));
		}
		string value = ((entries.Count == 1) ? Path.GetFileNameWithoutExtension(entries[0].Name) : tab.Title) + ".zip";
		string? name = await Dialogs.PromptAsync(this, L.T("Sbalit do ZIP"), L.F($"Vytvořit archiv ve složce {target.Location.Path}"), value, L.T("Sbalit"), selectStem: true);
		if (name == null)
		{
			return;
		}
		if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
		{
			name += ".zip";
		}
		CopyEngine.CheckName(target.FileSystem, name);
		string path = target.Location.Child(name).Path;
		if (File.Exists(path))
		{
			throw new IOException(L.F($"„{name}“ už existuje. Do hotového archivu soubory přidáš tak, že ho otevřeš a zkopíruješ je dovnitř."));
		}
		ZipFileSystem.CreateEmpty(path);
		IFileSystem zip = _state.OpenArchive(path)!;
		OperationResult? result = null;
		try
		{
			result = await RunCopyAsync(L.F($"Balím {name}"), (CopyEngine engine, JobVm job) => engine.RunAsync(CopyEngine.Items(tab.Location, entries, new Twinfile.Core.FileSystems.Location(zip, "/")), move: false, job, job.Token), tab.FileSystem);
		}
		finally
		{
			if (result is null)
			{
				File.Delete(path);
			}
		}
		await target.ReloadAsync(name);
		await ShowErrorsAsync(result);
	}

	private async Task SwapAsync()
	{
		TabVm left = Left.Vm.Tab;
		TabVm right = Right.Vm.Tab;
		Place place = left.Place;
		await left.GoAsync(right.Place);
		await right.GoAsync(place);
	}

	private async Task<List<IStorageItem>> StorageItemsAsync(IEnumerable<FileEntry> entries)
	{
		List<IStorageItem> items = new List<IStorageItem>();
		foreach (FileEntry entry in entries)
		{
			IStorageItem? item = entry.IsDirectory
				? await StorageProvider.TryGetFolderFromPathAsync(entry.Path)
				: await StorageProvider.TryGetFileFromPathAsync(entry.Path);
			if (item != null)
			{
				items.Add(item);
			}
		}
		return items;
	}

	private async Task ClipboardCopyAsync(bool cut)
	{
		TabVm tab = _active.Vm.Tab;
		if (tab.Targets.Count != 0 && Clipboard != null)
		{
			if (cut)
			{
				RequireWritable(tab.FileSystem);
			}
			_clip = new FileClip(tab.Location, tab.Targets, cut);
			if (!(tab.FileSystem is LocalFileSystem) || cut)
			{
				await Clipboard.ClearAsync();
				return;
			}
			IClipboard clipboard = Clipboard;
			await clipboard.SetFilesAsync(await StorageItemsAsync(_clip.Entries));
		}
	}

	private async Task ClipboardPasteAsync()
	{
		Twinfile.Core.FileSystems.Location target = _active.Vm.Tab.Location;
		IStorageItem[]? items = ((Clipboard != null) ? (await Clipboard.TryGetFilesAsync()) : null);
		List<FileEntry> copied = await PathsAsync(items);
		FileClip? clip = _clip;
		if (clip is null || (copied.Count != 0 && !copied.Select((FileEntry e) => e.Path).ToHashSet().SetEquals(clip.Entries.Select((FileEntry e) => e.Path))))
		{
			await TransferAsync(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, ""), copied, target, move: false, confirm: false);
			return;
		}
		if (clip.Cut)
		{
			_clip = null;
		}
		await TransferAsync(clip.Source, clip.Entries, target, clip.Cut, confirm: false);
	}

	private static async Task<List<FileEntry>> PathsAsync(IEnumerable<IStorageItem>? items)
	{
		List<FileEntry> result = new List<FileEntry>();
		foreach (IStorageItem item in items ?? [])
		{
			if (item.TryGetLocalPath() is { } path && await LocalFileSystem.Instance.FindAsync(Path.TrimEndingDirectorySeparator(path)) is { } entry)
			{
				result.Add(entry);
			}
		}
		return result;
	}

	private async Task DragAsync(PanelView panel, PointerPressedEventArgs press)
	{
		TabVm tab = panel.Vm.Tab;
		if (tab.Targets.Count == 0)
		{
			return;
		}
		_drag = new FileClip(tab.Location, tab.Targets, Cut: false);
		if (OperatingSystem.IsWindows() && !(tab.FileSystem is LocalFileSystem))
		{
			DragRemote(press, _drag);
			return;
		}
		DataTransfer data = new DataTransfer();
		if (tab.FileSystem is LocalFileSystem)
		{
			foreach (IStorageItem item in await StorageItemsAsync(_drag.Entries))
			{
				data.Add(DataTransferItem.CreateFile(item));
			}
		}
		else
		{
			data.Add(DataTransferItem.CreateText(string.Join("\n", _drag.Entries.Select((FileEntry e) => e.Path))));
		}
		try
		{
			await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy | DragDropEffects.Move);
		}
		finally
		{
			_drag = null;
		}
	}

	/// <summary>Soubory z archivu nebo ze serveru se rozbalí či stáhnou až po puštění v jiném programu.</summary>
	private void DragRemote(PointerPressedEventArgs press, FileClip drag)
	{
		string folder = _state.NewTempFolder();
		DelayedFiles files = new DelayedFiles(ShellDrag.Paths(folder, drag.Entries.Select((FileEntry e) => e.Name)), async () =>
		{
			string what = drag.Entries.Count == 1 ? "„" + drag.Entries[0].Name + "“" : Format.Items(drag.Entries.Count);
			Twinfile.Core.FileSystems.Location target = new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, folder);
			OperationResult? result = await RunCopyAsync(L.F($"Připravuji {what}"), (CopyEngine engine, JobVm job) => engine.RunAsync(CopyEngine.Items(drag.Source, drag.Entries, target), move: false, job, job.Token), drag.Source.FileSystem);
			if (result == null)
			{
				throw new OperationCanceledException();
			}
			// Na zavření okna s chybami cílový program čekat nemá.
			Dispatcher.UIThread.Post(async () => await ShowErrorsAsync(result));
		});
		try
		{
			ShellDrag.Start(press, files);
		}
		finally
		{
			_drag = null;
			if (files.IsUnused)
			{
				Directory.Delete(folder);
			}
		}
	}

	private void OnDragOver(PanelView panel, DragEventArgs e)
	{
		bool allowed = panel.Vm.Tab is { FileSystem.CanWrite: true } && (_drag != null || e.DataTransfer.Contains(DataFormat.File));
		bool move = _drag != null && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		e.DragEffects = !allowed ? DragDropEffects.None : move ? DragDropEffects.Move : DragDropEffects.Copy;
		e.Handled = true;
	}

	private async Task DropAsync(PanelView panel, DragEventArgs e)
	{
		e.Handled = true;
		TabVm tab = panel.Vm.Tab;
		FileEntry? folder = panel.List.FolderAt(e.GetPosition(panel.List));
		Twinfile.Core.FileSystems.Location? target = ((folder is null) ? tab.Location : (tab.Location with
		{
			Path = folder.Path
		}));
		FileClip? drag = _drag;
		if (drag is not null)
		{
			if (!(drag.Source == target) && (folder is null || !drag.Entries.Any((FileEntry x) => x.Path == folder.Path)))
			{
				await TransferAsync(drag.Source, drag.Entries, target, e.KeyModifiers.HasFlag(KeyModifiers.Shift), confirm: true);
			}
		}
		else
		{
			Twinfile.Core.FileSystems.Location location = new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, "");
			await TransferAsync(location, await PathsAsync(e.DataTransfer.TryGetFiles()), target, move: false, confirm: true);
		}
	}

	private async Task CompareFoldersAsync()
	{
		TabVm left = Left.Vm.Tab;
		TabVm right = Right.Vm.Tab;
		HashSet<string> selected = left.Selected.Concat(right.Selected).ToHashSet();
		CompareWindow compareWindow = new CompareWindow(_state, _jobs, left.Location, right.Location, selected);
		compareWindow.Changed += async () =>
		{
			await RefreshAsync();
		};
		compareWindow.Closed += (_, _) => ReleaseServers();
		compareWindow.Show(this);
		await compareWindow.CompareAsync();
	}

	private async Task CompareFilesAsync()
	{
		TabVm tab = Active.Vm.Tab;
		TabVm other = Other.Vm.Tab;
		if (tab.Selected.Count == 2 && tab.Targets.All((FileEntry t) => !t.IsDirectory))
		{
			await DiffWindow.OpenAsync(this, _state, tab.FileSystem, tab.Targets[0], tab.FileSystem, tab.Targets[1]);
			return;
		}
		FileEntry? current = tab.Current;
		if (current is null || current.IsDirectory)
		{
			throw new InvalidOperationException(L.T("Postav kurzor na soubor, který chceš porovnat."));
		}
		FileEntry? counterpart = other.Rows.FirstOrDefault((FileEntry e) => e.Name == current.Name && !e.IsDirectory) ?? other.Current;
		if (counterpart is null || counterpart.IsDirectory)
		{
			throw new InvalidOperationException(L.T("V druhém panelu není soubor, se kterým by šlo porovnávat."));
		}
		(FileEntry left, FileEntry right) = Active == Left ? (current, counterpart) : (counterpart, current);
		await DiffWindow.OpenAsync(this, _state, Left.Vm.Tab.FileSystem, left, Right.Vm.Tab.FileSystem, right);
	}

	private string RequireLocalFolder()
	{
		return CommandBar.Directory() ?? throw new NotSupportedException(L.T("Terminál jde otevřít jen ve složce na disku."));
	}

	private async Task ToggleTerminalAsync()
	{
		if (Terminals.IsVisible && Terminals.IsKeyboardFocusWithin)
		{
			Terminals.Hide();
		}
		else if (!Terminals.Reveal(_active.Vm.Tab.FileSystem as SftpFileSystem))
		{
			await OpenTerminalAsync();
		}
	}

	private void NewTerminal(ShellKind kind)
	{
		Terminals.Open(kind, RequireLocalFolder());
	}

	private Task OpenTerminalWindowAsync()
	{
		CommandLine.OpenTerminal(CommandBar.Kind, RequireLocalFolder());
		return Task.CompletedTask;
	}

	private Task SearchAsync()
	{
		SearchWindow searchWindow = new SearchWindow(_state, _active.Vm.Tab.Place);
		searchWindow.Located += async (Place place, string name) =>
		{
			await GuardAsync(async () =>
			{
				await _active.Vm.Tab.GoAsync(place, name);
				Activate();
				_active.List.Focus();
			});
		};
		searchWindow.ViewRequested += async (IFileSystem fs, FileEntry entry) =>
		{
			await GuardAsync(() => ViewFileAsync(fs, entry));
		};
		searchWindow.Closed += (_, _) => ReleaseServers();
		searchWindow.Show(this);
		return Task.CompletedTask;
	}

	private void ShowPlaces(PanelView panel, Control anchor)
	{
		MenuFlyout menuFlyout = new MenuFlyout();
		foreach ((string name, string path) in QuickPlaces().Concat(Drives()))
		{
			menuFlyout.Items.Add(Item(name, () => panel.Vm.Tab.GoAsync(new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, path))));
		}
		menuFlyout.Items.Add(new Separator());
		foreach (ConnectionProfile c in _state.Settings.Connections)
		{
			MenuItem menuItem = new MenuItem
			{
				Header = c.Name.Replace("_", "__") + " (" + c.Kind.ToString().ToUpperInvariant() + ")"
			};
			menuItem.Items.Add(Item(L.T("Připojit"), () => ConnectAsync(panel, c, null)));
			if (_state.IsConnected(c))
			{
				menuItem.Items.Add(Item(L.T("Odpojit"), () => DisconnectAsync(c)));
			}
			menuItem.Items.Add(Item(L.T("Upravit…"), () => EditConnectionAsync(c)));
			menuItem.Items.Add(Item(L.T("Odebrat"), () => RemoveConnectionAsync(c)));
			menuFlyout.Items.Add(menuItem);
		}
		menuFlyout.Items.Add(Item(L.T("Nové připojení…"), NewConnectionAsync));
		menuFlyout.ShowAt(anchor);
		MenuItem Item(string header, Func<Task> action)
		{
			MenuItem menuItem2 = new MenuItem();
			menuItem2.Header = header.Replace("_", "__");
			menuItem2.Click += async (object? _, RoutedEventArgs _) =>
			{
				panel.List.Focus();
				await GuardAsync(action);
			};
			return menuItem2;
		}
	}

	private async Task EditConnectionAsync(ConnectionProfile profile)
	{
		if (await Dialogs.ConnectionAsync(this, profile) is var (edited, secret, remember))
		{
			// Na jiném serveru nebo portu odpovídá jiný klíč, ověří se znovu.
			if (edited.Address != profile.Address || edited.Port != profile.Port || edited.Kind != profile.Kind)
			{
				profile.HostFingerprint = null;
			}
			profile.Kind = edited.Kind;
			profile.Name = edited.Name;
			profile.Address = edited.Address;
			profile.Port = edited.Port;
			profile.User = edited.User;
			profile.PrivateKeyPath = edited.PrivateKeyPath;
			profile.Region = edited.Region;
			if (!remember)
			{
				profile.ProtectedSecret = null;
			}
			else if (!string.IsNullOrEmpty(secret))
			{
				profile.ProtectedSecret = Secrets.Protect(secret);
			}
			_state.Forget(profile);
			ReleaseServers();
			_state.Save();
			BuildTree();
		}
	}

	private async Task<bool> DisconnectAsync(ConnectionProfile profile)
	{
		return _state.ServerOf(profile) is not { } server || await DisconnectAsync(server);
	}

	private Task DisconnectTabAsync(PanelView panel)
	{
		return panel.Vm.Tab?.Place.Server is { } server ? DisconnectAsync(server) : Task.CompletedTask;
	}

	private async Task RemoveConnectionAsync(ConnectionProfile profile)
	{
		if (await Dialogs.ConfirmAsync(this, L.T("Odebrat připojení"), L.F($"Odebrat uložené připojení „{profile.Name}“?"), L.T("Odebrat")))
		{
			if (!await DisconnectAsync(profile))
			{
				return;
			}
			_state.Settings.Connections.Remove(profile);
			_state.Save();
			BuildTree();
		}
	}

	private async Task NewConnectionAsync()
	{
		if (await Dialogs.ConnectionAsync(this) is var (profile, secret, remember))
		{
			await ConnectAsync(_active, profile, secret);
			if (remember)
			{
				profile.ProtectedSecret = Secrets.Protect(secret ?? "");
			}
			_state.Settings.Connections.Add(profile);
			_state.Save();
			BuildTree();
		}
	}

	private async Task ConnectAsync(PanelView panel, ConnectionProfile profile, string? secret)
	{
		if (secret == null && profile.ProtectedSecret == null && profile.Kind != ConnectionKind.Smb && !(profile.Kind != ConnectionKind.Sftp && Connections.IsAnonymous(profile)) && !_state.IsConnected(profile))
		{
			secret = ((profile.PrivateKeyPath != null) ? "" : (await Dialogs.PromptAsync(this, profile.Name, (profile.Kind == ConnectionKind.S3) ? "Secret key" : L.T("Heslo"), "", L.T("Připojit"), selectStem: false, password: true)));
			if (secret == null)
			{
				throw new OperationCanceledException();
			}
		}
		while (true)
		{
			_holdServers++;
			try
			{
				CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30L));
				try
				{
					Twinfile.Core.FileSystems.Location location = await Task.Run(() => _state.ConnectAsync(profile, secret, timeout.Token));
					await panel.Vm.AddTabAsync(new Place(location));
					panel.List.Focus();
					break;
				}
				finally
				{
					if (timeout != null)
					{
						((IDisposable)timeout).Dispose();
					}
				}
			}
			catch (UnknownHostKeyException ex)
			{
				if (!(await Dialogs.ConfirmAsync(this, ex.Changed ? L.T("Změněný klíč serveru") : L.T("Neznámý server"), L.F($"{ex.Message}\n\nOtisk SHA256:\n{ex.Fingerprint}\n\nPokračuj, jen když otisk odpovídá tvému serveru."), ex.Changed ? L.T("Přijmout nový klíč") : L.T("Důvěřovat"))))
				{
					throw new OperationCanceledException();
				}
				profile.HostFingerprint = ex.Fingerprint;
				_state.Save();
			}
			finally
			{
				_holdServers--;
			}
		}
	}

	private void BuildContextMenu(PanelView panel)
	{
		ContextMenu contextMenu = panel.List.ContextMenu!;
		TabVm tab = panel.Vm.Tab;
		contextMenu.Items.Clear();
		FileEntry? current = tab.Current;
		if (current is not null)
		{
			Add(contextMenu, L.T("Otevřít"), "Enter", () => OpenAsync(panel, current));
			if (current.IsDirectory)
			{
				Add(contextMenu, L.T("Otevřít v nové záložce"), null, () => panel.Vm.AddTabAsync(tab.Place with
				{
					Location = tab.Location with
					{
						Path = current.Path
					}
				}));
			}
			if (OperatingSystem.IsWindows() && CanUseWindowsShell(tab) && !current.IsDirectory)
			{
				Add(contextMenu, L.T("Otevřít v programu…"), null, Do(() =>
				{
					WindowsShell.OpenWith(this, current.Path);
				}));
				if (Path.GetExtension(current.Name).ToLowerInvariant() is ".exe" or ".bat" or ".cmd" or ".msc")
				{
					Add(contextMenu, L.T("Spustit jako správce"), null, Do(() =>
					{
						WindowsShell.RunAsAdministrator(this, current.Path);
					}));
				}
			}
			if (!current.IsDirectory && tab.FileSystem is LocalFileSystem && Archives.TryOpen(current.Name) != null)
			{
				Add(contextMenu, L.T("Rozbalit sem"), null, () => ExtractAsync(current, null));
				string folder = Path.GetFileNameWithoutExtension(current.Name);
				if (folder.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
				{
					folder = folder[..^4];
				}
				Add(contextMenu, L.F($"Rozbalit do složky „{folder}“"), null, () => ExtractAsync(current, folder));
			}
			if (tab.Selected.Count == 2 && tab.Targets.All((FileEntry t) => !t.IsDirectory))
			{
				Add(contextMenu, L.T("Porovnat označené soubory"), null, () =>
				{
					IReadOnlyList<FileEntry> targets = tab.Targets;
					return DiffWindow.OpenAsync(this, _state, tab.FileSystem, targets[0], tab.FileSystem, targets[1]);
				});
			}
			if (current.IsDirectory && tab.FileSystem is SftpFileSystem)
			{
				Add(contextMenu, L.T("Otevřít terminál zde"), null, () => OpenTerminalAsync(current.Path));
			}
			if (current.IsDirectory && tab.FileSystem is LocalFileSystem)
			{
				Add(contextMenu, L.T("Otevřít terminál zde"), null, () => OpenTerminalAsync(current.Path));
				MenuItem pin = new MenuItem
				{
					Header = L.T("Připnout do")
				};
				Target(pin, L.T("Rychlý přístup"), _state.Settings.Pinned);
				foreach (SidebarSection section in _state.Settings.Sections)
				{
					Target(pin, section.Name, section.Folders);
				}
				pin.Items.Add(new Separator());
				Add(pin, L.T("Nová sekce…"), null, () => NewSectionAsync(current.Path));
				contextMenu.Items.Add(pin);
			}
			if (!current.IsDirectory)
			{
				Add(contextMenu, L.T("Zobrazit"), _state.Shortcuts.Get("view"), ViewAsync);
				Add(contextMenu, L.T("Upravit"), _state.Shortcuts.Get("edit"), EditAsync);
			}
			contextMenu.Items.Add(new Separator());
			Add(contextMenu, L.T("Kopírovat"), "Ctrl+C", () => ClipboardCopyAsync(cut: false));
			Add(contextMenu, L.T("Vyjmout"), "Ctrl+X", () => ClipboardCopyAsync(cut: true));
		}
		Add(contextMenu, L.T("Vložit"), "Ctrl+V", ClipboardPasteAsync);
		contextMenu.Items.Add(new Separator());
		FileEntry? entry = tab.Current;
		if (entry is not null)
		{
			MenuItem menuItem = new MenuItem
			{
				Header = L.T("Štítek")
			};
			foreach ((string name, TagColor color) in new[]
			{
				(L.T("Červený"), TagColor.Red),
				(L.T("Oranžový"), TagColor.Orange),
				(L.T("Žlutý"), TagColor.Yellow),
				(L.T("Zelený"), TagColor.Green),
				(L.T("Modrý"), TagColor.Blue),
				(L.T("Fialový"), TagColor.Purple),
				(L.T("Šedý"), TagColor.Gray)
			})
			{
				Add(menuItem, name, null, Do(() =>
				{
					SetTag(color);
				})).Icon = new Ellipse
				{
					Width = 10.0,
					Height = 10.0,
					Fill = FileList.TagBrush(color)
				};
			}
			Add(menuItem, L.T("Bez štítku"), null, Do(() =>
			{
				SetTag(null);
			}));
			contextMenu.Items.Add(menuItem);
			Add(contextMenu, L.T("Sbalit do ZIP"), _state.Shortcuts.Get("pack"), PackAsync);
			Add(contextMenu, L.T("Kopírovat cestu"), null, async () =>
			{
				if (Clipboard is { } clipboard)
				{
					await clipboard.SetTextAsync(string.Join(Environment.NewLine, tab.Targets.Select((FileEntry t) => t.Path)));
				}
			});
			if (OperatingSystem.IsWindows() && tab.FileSystem is LocalFileSystem)
			{
				Add(contextMenu, L.T("Ukázat v Průzkumníku"), null, Do(() =>
				{
					Process.Start("explorer.exe", "/select,\"" + entry.Path + "\"")?.Dispose();
				}));
			}
			contextMenu.Items.Add(new Separator());
			Add(contextMenu, L.T("Přejmenovat"), _state.Shortcuts.Get("rename"), RenameAsync);
			Add(contextMenu, L.T("Smazat"), "Delete", () => DeleteAsync(permanent: false));
		}
		Add(contextMenu, L.T("Nová složka"), _state.Shortcuts.Get("newFolder"), NewFolderAsync);
		MenuItem scripts = new MenuItem { Header = L.T("Skripty") };
		FillScripts(scripts.Items, panel);
		contextMenu.Items.Add(scripts);
		if (tab.Current is null)
		{
			return;
		}
		contextMenu.Items.Add(new Separator());
		if (CanUseWindowsShell(tab))
		{
			contextMenu.Items.Add(WindowsSubmenu(tab.Targets.Select((FileEntry t) => t.Path).ToList()));
		}
		Add(contextMenu, L.T("Vlastnosti"), _state.Shortcuts.Get("properties"), PropertiesAsync);
		MenuItem Add(ItemsControl parent, string header, string? gesture, Func<Task> action)
		{
			MenuItem menuItem2 = new MenuItem
			{
				Header = header,
				InputGesture = (string.IsNullOrEmpty(gesture) ? null : KeyGesture.Parse(gesture))
			};
			menuItem2.Click += async (object? _, RoutedEventArgs _) =>
			{
				await GuardAsync(action);
			};
			parent.Items.Add(menuItem2);
			return menuItem2;
		}
		void SetTag(TagColor? color2)
		{
			_state.Tags.Set(tab.FileSystem, tab.Targets.Select((FileEntry t) => t.Path), color2);
			Left.List.InvalidateVisual();
			Right.List.InvalidateVisual();
		}
		void Target(MenuItem parent, string name, List<string> folders)
		{
			string path = tab.Current!.Path;
			Add(parent, folders.Contains(path) ? ("✓ " + name) : name, null, Do(() =>
			{
				if (!folders.Remove(path))
				{
					folders.Add(path);
				}
				SaveSidebar();
			}));
		}
	}

	private static bool CanUseWindowsShell(TabVm tab)
	{
		return OperatingSystem.IsWindows() && tab.FileSystem is LocalFileSystem && tab.Current is not null;
	}

	private async void ShowWindowsMenu(bool extended)
	{
		await GuardAsync(async () =>
		{
			if (OperatingSystem.IsWindows())
			{
				List<string> paths = _active.Vm.Tab.Targets.Select((FileEntry t) => t.Path).ToList();
				if (paths.Count != 0 && WindowsShell.ShowMenu(this, paths, extended))
				{
					await RenameAsync();
				}
			}
		});
	}

	private async Task PropertiesAsync()
	{
		TabVm tab = _active.Vm.Tab;
		if (tab.Targets.Count == 0)
		{
			return;
		}
		if (!OperatingSystem.IsWindows() || !CanUseWindowsShell(tab))
		{
			await PropertiesWindow.ShowAsync(this, tab.FileSystem, tab.Targets);
			return;
		}
		WindowsShell.ShowProperties(this, tab.Targets.Select((FileEntry t) => t.Path).ToList());
	}

	private async Task ExtractAsync(FileEntry archive, string? folder)
	{
		TabVm tab = _active.Vm.Tab;
		IFileSystem fs = _state.OpenArchive(archive.Path)!;
		Twinfile.Core.FileSystems.Location target = tab.Location;
		if (folder != null)
		{
			target = target.Child(folder);
			if (await target.FileSystem.FindAsync(target.Path) is { IsDirectory: false })
			{
				throw new IOException(L.F($"„{folder}“ už existuje."));
			}
			await target.FileSystem.CreateDirectoryAsync(target.Path);
		}
		Twinfile.Core.FileSystems.Location root = new Twinfile.Core.FileSystems.Location(fs, fs.Root);
		IReadOnlyList<FileEntry> entries = await fs.ListAsync(root.Path);
		OperationResult? result = await RunCopyAsync(L.F($"Rozbaluji {archive.Name}"), (CopyEngine engine, JobVm job) => engine.RunAsync(CopyEngine.Items(root, entries, target), move: false, job, job.Token), target.FileSystem);
		await tab.ReloadAsync(folder);
		await ShowErrorsAsync(result);
	}
}
