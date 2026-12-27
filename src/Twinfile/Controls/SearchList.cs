using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.Core.Operations;

namespace Twinfile.App.Controls;

public sealed class SearchList : RowCanvas
{
	public List<SearchHit> Rows { get; } = new List<SearchHit>();

	public string Root { get; set; } = "";

	public override int Count => Rows.Count;

	public event Action<SearchHit>? Opened;

	protected override void DrawRow(DrawingContext g, int index, Rect r)
	{
		SearchHit hit = Rows[index];
		if (index == CursorRow)
		{
			g.FillRectangle(Colors.Selection, r);
		}
		else if (index % 2 == 1)
		{
			g.FillRectangle(Colors.Alternate, r);
		}
		if (index == CursorRow && IsFocused)
		{
			g.DrawRectangle(new Pen(Colors.Cursor, 1.5), r.Deflate(1.0), 3f);
		}
		double scale = TextSize / 13.0;
		double dateWidth = 122.0 * scale;
		double sizeWidth = 78.0 * scale;
		double nameWidth = Math.Min(260.0 * scale, r.Width * 0.3);
		Text(g, hit.Entry.Name, new Rect(10.0, r.Y, nameWidth - 14.0, r.Height), hit.Entry.IsDirectory ? Colors.Folder : Colors.Ink);
		string directory = hit.Directory;
		if (directory.StartsWith(Root, StringComparison.Ordinal))
		{
			directory = directory[Root.Length..].TrimStart('/', '\\');
		}
		double rest = r.Width - nameWidth - sizeWidth - dateWidth - 10.0;
		double directoryWidth = ((hit.Line == null) ? rest : (rest * 0.35));
		Text(g, directory, new Rect(nameWidth, r.Y, directoryWidth - 10.0, r.Height), Colors.Muted);
		if (hit.Line != null)
		{
			Text(g, hit.Line, new Rect(nameWidth + directoryWidth, r.Y, rest - directoryWidth - 8.0, r.Height), Colors.Ink, right: false, mono: true, bold: false, TextSize - 1.0);
		}
		Text(g, hit.Entry.IsDirectory ? "" : Format.Size(hit.Entry.Size), new Rect(r.Width - dateWidth - sizeWidth, r.Y, sizeWidth - 10.0, r.Height), Colors.Muted, right: true);
		Text(g, Format.Date(hit.Entry.ModifiedUtc), new Rect(r.Width - dateWidth, r.Y, dateWidth, r.Height), Colors.Muted);
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
		int row = RowAt(e.GetPosition(this));
		if (row >= 0)
		{
			CursorRow = row;
			ShowCursor();
			if (e.ClickCount == 2)
			{
				Opened?.Invoke(Rows[row]);
			}
		}
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled || Count == 0)
		{
			return;
		}
		if (Moved(e.Key) is { } row)
		{
			CursorRow = row;
			ShowCursor();
		}
		else
		{
			if (e.Key != Key.Return)
			{
				return;
			}
			Opened?.Invoke(Rows[CursorRow]);
		}
		e.Handled = true;
	}
}
