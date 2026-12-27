using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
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
using Twinfile.App.Controls;
using Twinfile.App.Services;
using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Viewing;

namespace Twinfile.App.Views;

public partial class DiffWindow : Window
{
	private const long TextLimit = 20971520L;

	private string[] _a = Array.Empty<string>();

	private string[] _b = Array.Empty<string>();

	private Shortcuts? _shortcuts;

	public DiffList List { get; } = new DiffList();

	public DiffWindow()
	{
		InitializeComponent();
		Host.Children.Add(List.WithScrollBar());
		Next.Click += (object? _, RoutedEventArgs _) =>
		{
			List.Jump(1);
		};
		Previous.Click += (object? _, RoutedEventArgs _) =>
		{
			List.Jump(-1);
		};
		Whitespace.IsCheckedChanged += async (object? _, RoutedEventArgs _) =>
		{
			await CompareAsync();
		};
		KeyDown += (object? _, KeyEventArgs e) =>
		{
			if (e.Key == Key.Escape)
			{
				Close();
			}
			string? text = _shortcuts?.Find(ShortcutScope.Diff, e.Key, e.KeyModifiers);
			if (text != null)
			{
				List.Jump((text == "nextDifference") ? 1 : (-1));
			}
		};
		Opened += (object? _, EventArgs _) =>
		{
			List.Focus();
		};
	}

	public static async Task OpenAsync(Window owner, AppState state, IFileSystem leftFs, FileEntry l, IFileSystem rightFs, FileEntry r, string? leftName = null, string? rightName = null)
	{
		if (l.Size <= 20971520 && r.Size <= 20971520)
		{
			string pathA = await Task.Run(() => state.MaterializeAsync(leftFs, l, CancellationToken.None));
			string pathB = await Task.Run(() => state.MaterializeAsync(rightFs, r, CancellationToken.None));
			(string? left, string? right) = await Task.Run(() => (ReadText(pathA), ReadText(pathB)));
			// Null znamená, že to není text. Pak se porovnají jen bajty.
			if (left != null && right != null)
			{
				DiffWindow diffWindow = new DiffWindow
				{
					_a = TextDiff.SplitLines(left),
					_b = TextDiff.SplitLines(right),
					_shortcuts = state.Shortcuts
				};
				ToolTip.SetTip(diffWindow.Next, state.Shortcuts.Tip("nextDifference"));
				ToolTip.SetTip(diffWindow.Previous, state.Shortcuts.Tip("previousDifference"));
				diffWindow.LeftName.Text = leftName ?? l.Path;
				diffWindow.RightName.Text = rightName ?? r.Path;
				diffWindow.Show(owner);
				await diffWindow.CompareAsync();
				return;
			}
		}
		long? difference = await Task.Run(() => FolderComparer.FirstDifferenceAsync(leftFs, l, rightFs, r, CancellationToken.None));
		string title = L.T("Porovnání souborů");
		string files = $"{leftName ?? l.Path} ({Format.Size(l.Size)})\n{rightName ?? r.Path} ({Format.Size(r.Size)})\n\n";
		string result = difference is { } position
			? L.F($"Soubory se liší. První rozdíl je na pozici {position.ToString("#,0", Format.Culture)} (0x{position:X}).")
			: L.T("Soubory jsou bajt po bajtu stejné.");
		await Dialogs.MessageAsync(owner, title, files + result);
	}

	private static string? ReadText(string path)
	{
		using LargeFile largeFile = new LargeFile(path);
		if (largeFile.LooksBinary)
		{
			return null;
		}
		return File.ReadAllText(path, largeFile.Kind switch
		{
			TextKind.Windows1250 => Encoding.GetEncoding(1250), 
			TextKind.Utf16Le => Encoding.Unicode, 
			TextKind.Utf16Be => Encoding.BigEndianUnicode, 
			_ => Encoding.UTF8, 
		});
	}

	private async Task CompareAsync()
	{
		Summary.Text = L.T("Porovnávám…");
		bool ignore = Whitespace.IsChecked == true;
		IReadOnlyList<DiffRow> readOnlyList = await Task.Run(() => TextDiff.Compare(_a, _b, ignore));
		List.SetRows(readOnlyList);
		int differenceBlocks = List.DifferenceBlocks;
		Summary.Text = ((differenceBlocks == 0) ? L.T("Soubory jsou stejné") : Format.Count(differenceBlocks, "rozdíl", "rozdíly", "rozdílů"));
		if (differenceBlocks > 0 && readOnlyList[0].Kind == DiffKind.Same)
		{
			List.Jump(1);
		}
	}
}
