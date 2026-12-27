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
		CheckBox[] array = new CheckBox[4] { OnlySelected, Recursive, ByContent, IgnoreTime };
		for (int i = 0; i < array.Length; i++)
		{
			array[i].IsCheckedChanged += async (object? _, RoutedEventArgs _) =>
			{
				await CompareAsync();
			};
		}
		(Control, string)[] array2 = new (Control, string)[13]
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
		};
		for (int i = 0; i < array2.Length; i++)
		{
			var (element, id) = array2[i];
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
		array = new CheckBox[3] { ShowSame, ShowDifferent, ShowSingle };
		for (int i = 0; i < array.Length; i++)
		{
			array[i].IsCheckedChanged += (object? _, RoutedEventArgs _) =>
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
			IReadOnlyList<CompareRow> targets = List.Targets;
			if (targets != null && targets.Count >= 1)
			{
				CompareRow row = targets[0];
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
		RunButton.IsEnabled = false;
		Summary.Text = L.T("Porovnávám…");
		Progress<string> progress = new Progress<string>((string p) =>
		{
			if (comparing == _comparing && !RunButton.IsEnabled)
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
				RunButton.IsEnabled = true;
				ApplyFilter();
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			Summary.Text = L.T("Porovnání selhalo: ") + ex2.Message;
		}
	}

	private async void OnShortcut(object? sender, KeyEventArgs e)
	{
		string text = _state.Shortcuts.Find(ShortcutScope.Compare, e.Key, e.KeyModifiers);
		if (text == null)
		{
			return;
		}
		bool flag = !List.IsFocused && e.KeyModifiers == KeyModifiers.None;
		if (flag)
		{
			Key key = e.Key;
			bool flag2 = ((key < Key.F1 || key > Key.F24) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return;
		}
		e.Handled = true;
		if (text == null)
		{
			return;
		}
		switch (text.Length)
		{
		case 4:
			switch (text[0])
			{
			case 's':
				if (text == "skip")
				{
					List.SetAction(SyncAction.None);
				}
				break;
			case 'd':
				if (text == "diff")
				{
					IReadOnlyList<CompareRow> targets = List.Targets;
					if (targets != null && targets.Count >= 1)
					{
						CompareRow row = targets[0];
						await OpenDiffAsync(row);
					}
				}
				break;
			}
			break;
		case 10:
			switch (text[0])
			{
			case 'd':
				if (text == "deleteLeft")
				{
					List.SetAction(SyncAction.DeleteLeft);
				}
				break;
			case 'i':
				if (text == "ignoreTime")
				{
					Flip(IgnoreTime);
				}
				break;
			case 's':
				if (text == "showSingle")
				{
					Flip(ShowSingle);
				}
				break;
			}
			break;
		case 7:
			if (text == "toRight")
			{
				List.SetAction(SyncAction.CopyToRight);
			}
			break;
		case 6:
			if (text == "toLeft")
			{
				List.SetAction(SyncAction.CopyToLeft);
			}
			break;
		case 11:
			if (text == "deleteRight")
			{
				List.SetAction(SyncAction.DeleteRight);
			}
			break;
		case 3:
			if (text == "run" && RunButton.IsEnabled)
			{
				await RunAsync();
			}
			break;
		case 5:
			if (text == "again")
			{
				await CompareAsync();
			}
			break;
		case 9:
			if (text == "byContent")
			{
				Flip(ByContent);
			}
			break;
		case 8:
			if (text == "showSame")
			{
				Flip(ShowSame);
			}
			break;
		case 13:
			if (text == "showDifferent")
			{
				Flip(ShowDifferent);
			}
			break;
		case 12:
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
		List<(CompareItem Item, SyncAction Action)> plan;
		if (RunButton.IsEnabled || _all.Count != 0)
		{
			plan = Plan();
			int num = N(SyncAction.DeleteLeft) + N(SyncAction.DeleteRight);
			int num2 = Enumerable.Count(_all, (CompareRow r) => r.Item.State == CompareState.Same);
			Summary.Text = L.F($"Doprava {N(SyncAction.CopyToRight)} · doleva {N(SyncAction.CopyToLeft)}") + ((num > 0) ? L.F($" · smazat {num}") : "") + L.F($" · stejných {num2}");
			RunButton.IsEnabled = plan.Count > 0;
			RunButton.Content = ((plan.Count == 0) ? L.T("Není co provést") : L.F($"Provést ({plan.Count:#,0})"));
		}
		int N(SyncAction a)
		{
			return Enumerable.Count(plan, ((CompareItem Item, SyncAction Action) p) => p.Action == a);
		}
	}

	private async Task OpenDiffAsync(CompareRow row)
	{
		try
		{
			CompareItem item = row.Item;
			if ((object)item == null || item.IsDirectory)
			{
				return;
			}
			FileEntry left = item.Left;
			if ((object)left != null)
			{
				FileEntry right = item.Right;
				if ((object)right != null)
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
		(IFileSystem, bool)[] array = new (IFileSystem, bool)[2]
		{
			(_right.FileSystem, plan.Any(((CompareItem Item, SyncAction Action) p) =>
			{
				SyncAction item = p.Action;
				return (item == SyncAction.CopyToRight || item == SyncAction.DeleteRight) ? true : false;
			})),
			(_left.FileSystem, plan.Any(((CompareItem Item, SyncAction Action) p) =>
			{
				SyncAction item = p.Action;
				return (uint)(item - 2) <= 1u;
			}))
		};
		for (int num = 0; num < array.Length; num++)
		{
			(IFileSystem, bool) tuple = array[num];
			var (fileSystem, _) = tuple;
			if (tuple.Item2 && !fileSystem.CanWrite)
			{
				await Dialogs.MessageAsync(this, L.T("Jen pro čtení"), L.F($"Do {fileSystem.DisplayName} nejde zapisovat."));
				return;
			}
		}
		int num2 = Enumerable.Count(plan, ((CompareItem Item, SyncAction Action) p) =>
		{
			SyncAction item = p.Action;
			if ((uint)(item - 1) <= 1u)
			{
				var (compareItem, _) = p;
				if ((object)compareItem != null && (object)compareItem.Left != null)
				{
					return (object)compareItem.Right != null;
				}
				return false;
			}
			return false;
		});
		int num3 = Enumerable.Count(plan, ((CompareItem Item, SyncAction Action) p) =>
		{
			SyncAction item = p.Action;
			return (uint)(item - 3) <= 1u;
		});
		string text = L.F(FormattableStringFactory.Create("Provést {0}?", Format.Count(plan.Count, "akci", "akce", "akcí"))) + ((num2 > 0) ? L.F($"\nPřepíše se {Format.Files(num2)}.") : "") + ((num3 > 0) ? L.F($"\nSmaže se {Format.Items(num3)}.") : "");
		if (!(await Dialogs.ConfirmAsync(this, L.T("Synchronizovat"), text, L.T("Provést"))))
		{
			return;
		}
		RunButton.IsEnabled = false;
		try
		{
			OperationResult operationResult = await _jobs.RunAsync(L.T("Synchronizuji složky"), (JobVm job) => SyncRunner.RunAsync(_left, _right, plan, job, job.Token), _left.FileSystem, _right.FileSystem);
			if ((object)operationResult != null)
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
		Changed?.Invoke();
		await CompareAsync();
	}
}
