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
		SearchHit searchHit = Rows[index];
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
		double num = TextSize / 13.0;
		double num2 = 78.0 * num;
		double num3 = 122.0 * num;
		double num4 = num2;
		double num5 = Math.Min(260.0 * num, r.Width * 0.3);
		Text(g, searchHit.Entry.Name, new Rect(10.0, r.Y, num5 - 14.0, r.Height), searchHit.Entry.IsDirectory ? Colors.Folder : Colors.Ink);
		string text;
		if (!searchHit.Directory.StartsWith(Root, StringComparison.Ordinal))
		{
			text = searchHit.Directory;
		}
		else
		{
			string directory = searchHit.Directory;
			int length = Root.Length;
			text = directory.Substring(length, directory.Length - length).TrimStart(new char[2] { '/', '\\' });
		}
		string text2 = text;
		double num6 = r.Width - num5 - num4 - num3 - 10.0;
		double num7 = ((searchHit.Line == null) ? num6 : (num6 * 0.35));
		Text(g, text2, new Rect(num5, r.Y, num7 - 10.0, r.Height), Colors.Muted);
		if (searchHit.Line != null)
		{
			Text(g, searchHit.Line, new Rect(num5 + num7, r.Y, num6 - num7 - 8.0, r.Height), Colors.Ink, right: false, mono: true, bold: false, TextSize - 1.0);
		}
		Text(g, searchHit.Entry.IsDirectory ? "" : Format.Size(searchHit.Entry.Size), new Rect(r.Width - num3 - num4, r.Y, num4 - 10.0, r.Height), Colors.Muted, right: true);
		Text(g, Format.Date(searchHit.Entry.ModifiedUtc), new Rect(r.Width - num3, r.Y, num3, r.Height), Colors.Muted);
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
		int num = RowAt(e.GetPosition(this));
		if (num >= 0)
		{
			CursorRow = num;
			ShowCursor();
			if (e.ClickCount == 2)
			{
				Opened?.Invoke(Rows[num]);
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
		int? num = Moved(e.Key);
		if (num.HasValue)
		{
			int valueOrDefault = num.GetValueOrDefault();
			CursorRow = valueOrDefault;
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
