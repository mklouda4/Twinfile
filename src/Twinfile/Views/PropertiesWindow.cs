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
		if (entries != null && entries.Count == 1)
		{
			FileEntry fileEntry = entries[0];
			Row(L.T("Jméno"), Value(fileEntry.Name));
			string name = L.T("Typ");
			object text2;
			if (!fileEntry.IsDirectory)
			{
				string text = Path.GetExtension(fileEntry.Name).TrimStart('.').ToUpperInvariant();
				text2 = ((text != null && text.Length > 0) ? text : L.T("Soubor"));
			}
			else
			{
				text2 = L.T("Složka");
			}
			Row(name, Value((string)text2));
			Row(L.T("Cesta"), Value(fileEntry.Path));
			string text3 = Format.Date(fileEntry.ModifiedUtc);
			if (text3 != null && text3.Length > 0)
			{
				Row(L.T("Změněno"), Value(text3));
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
		void Row(string text4, Control value)
		{
			int count = grid.RowDefinitions.Count;
			grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
			TextBlock textBlock = new TextBlock
			{
				Text = text4,
				Classes = { "muted" }
			};
			Grid.SetRow(textBlock, count);
			Grid.SetRow(value, count);
			Grid.SetColumn(value, 1);
			grid.Children.Add(textBlock);
			grid.Children.Add(value);
		}
		static Control Value(string text4)
		{
			return new SelectableTextBlock
			{
				Text = text4,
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
		long bytes = 0L;
		int files = 0;
		int unreadable = 0;
		Stack<FileEntry> pending = new Stack<FileEntry>(entries);
		try
		{
			FileEntry result;
			while (pending.TryPop(out result))
			{
				if (!result.IsDirectory)
				{
					bytes += result.Size;
					files++;
				}
				else
				{
					if (result.IsLink)
					{
						continue;
					}
					Report(done: false);
					try
					{
						foreach (FileEntry item in await fs.ListAsync(result.Path, closed.Token))
						{
							pending.Push(item);
						}
					}
					catch (Exception ex) when (!(ex is OperationCanceledException))
					{
						unreadable++;
					}
				}
			}
			Report(done: true);
		}
		catch (OperationCanceledException)
		{
		}
		void Report(bool done)
		{
			window.SizeText.Text = Format.Size(bytes) + " (" + bytes.ToString("#,0", Format.Culture) + " B)" + (entries.Any((FileEntry e) => e.IsDirectory) ? ("\n" + Format.Files(files)) : "") + ((unreadable > 0) ? ("\n" + L.F($"Nejde přečíst složek: {unreadable}")) : "") + (done ? "" : " …");
		}
	}
}
