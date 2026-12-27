using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.App.Views;

public sealed class PropertiesWindow : Window
{
	public TextBlock SizeText { get; } = new TextBlock
	{
		TextWrapping = TextWrapping.Wrap
	};

	private PropertiesWindow(IReadOnlyList<FileEntry> entries)
	{
		Title = L.T("Vlastnosti");
		Width = 480.0;
		SizeToContent = SizeToContent.Height;
		CanResize = false;
		ShowInTaskbar = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		Grid grid = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("110,*"),
			Margin = new Thickness(20.0),
			RowSpacing = 8.0
		};
		if (entries.Count == 1)
		{
			FileEntry entry = entries[0];
			string extension = Path.GetExtension(entry.Name).TrimStart('.').ToUpperInvariant();
			Row(L.T("Jméno"), Value(entry.Name));
			Row(L.T("Typ"), Value(entry.IsDirectory ? L.T("Složka") : extension != "" ? extension : L.T("Soubor")));
			Row(L.T("Cesta"), Value(entry.Path));
			string changed = Format.Date(entry.ModifiedUtc);
			if (changed != "")
			{
				Row(L.T("Změněno"), Value(changed));
			}
		}
		else
		{
			Row(L.T("Vybráno"), Value(Format.Items(entries.Count)));
		}
		Row(L.T("Velikost"), SizeText);
		Content = grid;
		KeyDown += (object? _, KeyEventArgs k) =>
		{
			if (k.Key == Key.Escape)
			{
				Close();
			}
		};
		void Row(string name, Control value)
		{
			int count = grid.RowDefinitions.Count;
			grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
			TextBlock textBlock = new TextBlock
			{
				Text = name,
				Classes = { "muted" }
			};
			Grid.SetRow(textBlock, count);
			Grid.SetRow(value, count);
			Grid.SetColumn(value, 1);
			grid.Children.Add(textBlock);
			grid.Children.Add(value);
		}
		static Control Value(string text)
		{
			return new SelectableTextBlock
			{
				Text = text,
				TextWrapping = TextWrapping.Wrap
			};
		}
	}

	public static async Task ShowAsync(Window owner, IFileSystem fs, IReadOnlyList<FileEntry> entries)
	{
		PropertiesWindow window = new PropertiesWindow(entries);
		CancellationTokenSource closed = new CancellationTokenSource();
		window.Closed += (object? _, EventArgs _) =>
		{
			closed.Cancel();
		};
		window.Show(owner);
		try
		{
			Report(await FolderSize.MeasureAsync(fs, entries, new Progress<FolderTotal>(total => Report(total, done: false)), closed.Token), done: true);
		}
		catch (OperationCanceledException)
		{
		}
		void Report(FolderTotal total, bool done)
		{
			window.SizeText.Text = Format.Size(total.Bytes) + " (" + total.Bytes.ToString("#,0", Format.Culture) + " B)" + (entries.Any((FileEntry e) => e.IsDirectory) ? ("\n" + Format.Files(total.Files)) : "") + ((total.Unreadable > 0) ? ("\n" + L.F($"Nejde přečíst složek: {total.Unreadable}")) : "") + (done ? "" : " …");
		}
	}
}
