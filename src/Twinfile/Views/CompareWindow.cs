using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Markup.Xaml.MarkupExtensions.CompiledBindings;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Media;
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

public partial class CompareWindow : Window, IServerWindow
{
	private readonly AppState _state;

	private readonly JobList _jobs;

	private readonly Twinfile.Core.FileSystems.Location _left;

	private readonly Twinfile.Core.FileSystems.Location _right;

	private readonly IReadOnlySet<string> _selected;

	private List<CompareRow> _all = new List<CompareRow>();

	private CancellationTokenSource? _comparing;

	/// <summary>Seznam odpovídá poslednímu porovnání. Dokud se porovnává, plán v něm je starý a nesmí jít provést.</summary>
	private bool _isCurrent;

	private bool _isSyncing;

	public CompareList List { get; } = new CompareList();

	public event Action? Changed;

	public CompareWindow()
		: this(new AppState(Path.GetTempPath()), new JobList(), new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, "/"), new Twinfile.Core.FileSystems.Location(LocalFileSystem.Instance, "/"), new HashSet<string>())
	{
	}

	bool IServerWindow.Uses(IFileSystem fs) => _left.FileSystem == fs || _right.FileSystem == fs;

	public CompareWindow(AppState state, JobList jobs, Twinfile.Core.FileSystems.Location left, Twinfile.Core.FileSystems.Location right, IReadOnlySet<string> selected)
	{
		_state = state;
		_jobs = jobs;
		_left = left;
		_right = right;
		InitializeComponent();
		_selected = selected;
		OnlySelected.IsVisible = selected.Count > 0;
		OnlySelected.IsChecked = selected.Count > 0;
		OnlySelected.Content = L.F($"Jen označené ({selected.Count})");
		Recursive.IsChecked = state.Settings.CompareRecursive;
		ByContent.IsChecked = state.Settings.CompareByContent;
		IgnoreTime.IsChecked = state.Settings.CompareIgnoreTime;
		foreach (CheckBox box in new[] { OnlySelected, Recursive, ByContent, IgnoreTime })
		{
			box.IsCheckedChanged += async (object? _, RoutedEventArgs _) =>
			{
				await CompareAsync();
			};
		}
		foreach ((Control element, string id) in new (Control, string)[]
		{
			(ToRight, "toRight"),
			(ToLeft, "toLeft"),
			(Skip, "skip"),
			(DeleteLeft, "deleteLeft"),
			(DeleteRight, "deleteRight"),
			(ShowDiff, "diff"),
			(RunButton, "run"),
			(CompareButton, "again"),
			(ByContent, "byContent"),
			(IgnoreTime, "ignoreTime"),
			(ShowSame, "showSame"),
			(ShowDifferent, "showDifferent"),
			(ShowSingle, "showSingle")
		})
		{
			ToolTip.SetTip(element, state.Shortcuts.Tip(id));
		}
		AddHandler(InputElement.KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
		Host.Children.Add(List.WithScrollBar());
		JobsView.ItemsSource = jobs.Running;
		LeftPath.Text = Describe(left);
		RightPath.Text = Describe(right);
		CompareButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await CompareAsync();
		};
		foreach (CheckBox box in new[] { ShowSame, ShowDifferent, ShowSingle })
		{
			box.IsCheckedChanged += (object? _, RoutedEventArgs _) =>
			{
				ApplyFilter();
			};
		}
		ToRight.Click += (object? _, RoutedEventArgs _) =>
		{
			List.SetAction(SyncAction.CopyToRight);
		};
		ToLeft.Click += (object? _, RoutedEventArgs _) =>
		{
			List.SetAction(SyncAction.CopyToLeft);
		};
		Skip.Click += (object? _, RoutedEventArgs _) =>
		{
			List.SetAction(SyncAction.None);
		};
		DeleteLeft.Click += (object? _, RoutedEventArgs _) =>
		{
			List.SetAction(SyncAction.DeleteLeft);
		};
		DeleteRight.Click += (object? _, RoutedEventArgs _) =>
		{
			List.SetAction(SyncAction.DeleteRight);
		};
		ShowDiff.Click += async (object? _, RoutedEventArgs _) =>
		{
			if (List.Targets is [var row, ..])
			{
				await OpenDiffAsync(row);
			}
		};
		List.Opened += async (CompareRow row) =>
		{
			await OpenDiffAsync(row);
		};
		List.ActionsChanged += UpdateSummary;
		RunButton.Click += async (object? _, RoutedEventArgs _) =>
		{
			await RunAsync();
		};
		KeyDown += (object? _, KeyEventArgs e) =>
		{
			if (e.Key == Key.Escape)
			{
				Close();
			}
		};
		Opened += (object? _, EventArgs _) =>
		{
			List.Focus();
		};
		Closed += (object? _, EventArgs _) =>
		{
			_comparing?.Cancel();
		};
	}

	private static string Describe(Twinfile.Core.FileSystems.Location l)
	{
		return ((l.FileSystem is LocalFileSystem) ? "" : (l.FileSystem.DisplayName + ":")) + l.Path;
	}

	public async Task CompareAsync()
	{
		_comparing?.Cancel();
		CancellationTokenSource comparing = (_comparing = new CancellationTokenSource());
		CompareOptions options = new CompareOptions
		{
			Recursive = (Recursive.IsChecked == true),
			ByContent = (ByContent.IsChecked == true),
			IgnoreTime = (IgnoreTime.IsChecked == true),
			IncludeHidden = _state.Settings.ShowHidden,
			Only = ((OnlySelected.IsChecked == true) ? _selected : null)
		};
		Settings settings = _state.Settings;
		Settings settings2 = _state.Settings;
		Settings settings3 = _state.Settings;
		bool recursive = options.Recursive;
		bool byContent = options.ByContent;
		bool ignoreTime = options.IgnoreTime;
		settings.CompareRecursive = recursive;
		settings2.CompareByContent = byContent;
		settings3.CompareIgnoreTime = ignoreTime;
		_isCurrent = false;
		RunButton.IsEnabled = false;
		Summary.Text = L.T("Porovnávám…");
		Progress<string> progress = new Progress<string>((string p) =>
		{
			if (comparing == _comparing && !_isCurrent)
			{
				Summary.Text = L.T("Porovnávám… ") + p;
			}
		});
		try
		{
			IReadOnlyList<CompareItem> source = await Task.Run(() => FolderComparer.CompareAsync(_left, _right, options, progress, comparing.Token));
			if (comparing == _comparing)
			{
				_all = source.Select((CompareItem i) => new CompareRow(i)).ToList();
				_isCurrent = true;
				ApplyFilter();
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			Summary.Text = L.T("Porovnání selhalo: ") + ex.Message;
		}
	}

	private async void OnShortcut(object? sender, KeyEventArgs e)
	{
		string? command = _state.Shortcuts.Find(ShortcutScope.Compare, e.Key, e.KeyModifiers);
		if (command == null)
		{
			return;
		}
		// Mimo seznam mají samotné klávesy svůj běžný význam, třeba mezerník na tlačítku.
		if (!List.IsFocused && e.KeyModifiers == KeyModifiers.None && e.Key is < Key.F1 or > Key.F24)
		{
			return;
		}
		e.Handled = true;
		switch (command)
		{
		case "toRight":
			List.SetAction(SyncAction.CopyToRight);
			break;
		case "toLeft":
			List.SetAction(SyncAction.CopyToLeft);
			break;
		case "skip":
			List.SetAction(SyncAction.None);
			break;
		case "deleteLeft":
			List.SetAction(SyncAction.DeleteLeft);
			break;
		case "deleteRight":
			List.SetAction(SyncAction.DeleteRight);
			break;
		case "diff":
			if (List.Targets is [var row, ..])
			{
				await OpenDiffAsync(row);
			}
			break;
		case "run":
			if (RunButton.IsEnabled)
			{
				await RunAsync();
			}
			break;
		case "again":
			await CompareAsync();
			break;
		case "byContent":
			Flip(ByContent);
			break;
		case "ignoreTime":
			Flip(IgnoreTime);
			break;
		case "showSame":
			Flip(ShowSame);
			break;
		case "showDifferent":
			Flip(ShowDifferent);
			break;
		case "showSingle":
			Flip(ShowSingle);
			break;
		}
		static void Flip(CheckBox box)
		{
			box.IsChecked = box.IsChecked != true;
		}
	}

	private void ApplyFilter()
	{
		List.SetRows(_all.Where((CompareRow r) =>
		{
			switch (r.Item.State)
			{
			case CompareState.Same:
				return ShowSame.IsChecked == true;
			case CompareState.LeftOnly:
			case CompareState.RightOnly:
				return ShowSingle.IsChecked == true;
			case CompareState.Error:
				return true;
			default:
				return ShowDifferent.IsChecked == true;
			}
		}).ToList());
		UpdateSummary();
	}

	private List<(CompareItem Item, SyncAction Action)> Plan()
	{
		return (from r in List.Rows
			where r.Action != SyncAction.None
			select (Item: r.Item, Action: r.Action)).ToList();
	}

	private void UpdateSummary()
	{
		List<(CompareItem Item, SyncAction Action)> plan = Plan();
		if (_isCurrent)
		{
			int deleted = N(SyncAction.DeleteLeft) + N(SyncAction.DeleteRight);
			int same = _all.Count((CompareRow r) => r.Item.State == CompareState.Same);
			Summary.Text = L.F($"Doprava {N(SyncAction.CopyToRight)} · doleva {N(SyncAction.CopyToLeft)}") + (deleted > 0 ? L.F($" · smazat {deleted}") : "") + L.F($" · stejných {same}");
			RunButton.IsEnabled = !_isSyncing && plan.Count > 0;
			RunButton.Content = ((plan.Count == 0) ? L.T("Není co provést") : L.F($"Provést ({plan.Count:#,0})"));
		}
		int N(SyncAction a)
		{
			return plan.Count(((CompareItem Item, SyncAction Action) p) => p.Action == a);
		}
	}

	private async Task OpenDiffAsync(CompareRow row)
	{
		try
		{
			CompareItem item = row.Item;
			if (item is null || item.IsDirectory)
			{
				return;
			}
			FileEntry? left = item.Left;
			if (left is not null)
			{
				FileEntry? right = item.Right;
				if (right is not null)
				{
					await DiffWindow.OpenAsync(this, _state, _left.FileSystem, left, _right.FileSystem, right);
				}
			}
		}
		catch (Exception ex)
		{
			await Dialogs.MessageAsync(this, L.T("Nepovedlo se"), ex.Message);
		}
	}

	private async Task RunAsync()
	{
		List<(CompareItem Item, SyncAction Action)> plan = Plan();
		if (plan.Count == 0)
		{
			return;
		}
		bool changesRight = plan.Any(p => p.Action is SyncAction.CopyToRight or SyncAction.DeleteRight);
		bool changesLeft = plan.Any(p => p.Action is SyncAction.CopyToLeft or SyncAction.DeleteLeft);
		foreach ((IFileSystem fileSystem, bool changes) in new[] { (_right.FileSystem, changesRight), (_left.FileSystem, changesLeft) })
		{
			if (changes && !fileSystem.CanWrite)
			{
				await Dialogs.MessageAsync(this, L.T("Jen pro čtení"), L.F($"Do {fileSystem.DisplayName} nejde zapisovat."));
				return;
			}
		}
		int overwritten = plan.Count(p => p.Action is SyncAction.CopyToRight or SyncAction.CopyToLeft && p.Item is { Left: not null, Right: not null });
		int deleted = plan.Count(p => p.Action is SyncAction.DeleteLeft or SyncAction.DeleteRight);
		IReadOnlySet<SyncAction> permanent = SyncRunner.PermanentDeletes(_left, _right, plan);
		int forever = plan.Count(p => permanent.Contains(p.Action));
		string text = L.F($"Provést {Format.Count(plan.Count, "akci", "akce", "akcí")}?")
			+ (overwritten > 0 ? L.F($"\nPřepíše se {Format.Files(overwritten)}.") : "")
			+ (deleted > forever ? L.F($"\nSmaže se {Format.Items(deleted - forever)}.") : "")
			+ (forever > 0 ? "\n" + L.F($"Smaže se {Format.Items(forever)}, a to natrvalo. Tohle nejde vrátit.") : "");
		if (!(await Dialogs.ConfirmAsync(this, L.T("Synchronizovat"), text, L.T("Provést"))))
		{
			return;
		}
		_isSyncing = true;
		RunButton.IsEnabled = false;
		try
		{
			OperationResult? operationResult = await _jobs.RunAsync(L.T("Synchronizuji složky"), (JobVm job) => SyncRunner.RunAsync(_left, _right, plan, job, job.Token, permanent), _left.FileSystem, _right.FileSystem);
			if (operationResult is not null)
			{
				IReadOnlyList<OperationError> errors = operationResult.Errors;
				if (errors != null && errors.Count > 0)
				{
					await Dialogs.MessageAsync(this, L.T("Některé položky selhaly"), string.Join("\n", from e in operationResult.Errors.Take(200)
						select e.Path + "\n    " + e.Message));
				}
			}
		}
		catch (Exception ex)
		{
			await Dialogs.MessageAsync(this, L.T("Nepovedlo se"), ex.Message);
		}
		_isSyncing = false;
		Changed?.Invoke();
		await CompareAsync();
	}
}
