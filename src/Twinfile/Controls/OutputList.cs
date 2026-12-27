using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Twinfile.App.Services;

namespace Twinfile.App.Controls;

public sealed class OutputList : RowCanvas
{
	private const int Limit = 50000;

	private readonly List<(string Text, OutputKind Kind)> _rows = new List<(string, OutputKind)>();

	private int _anchor;

	private Palette? _palette;

	protected override Palette Colors => _palette ?? (_palette = Palette.ForTerminal());

	public override int Count => _rows.Count;

	public string AllText => string.Join(Environment.NewLine, _rows.Select(((string Text, OutputKind Kind) r) => r.Text));

	public OutputList()
	{
		BaseRowHeight = 19.0;
	}

	protected override void OnLookChanged()
	{
		_palette = null;
		base.OnLookChanged();
	}

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		TerminalScheme.Changed += OnLookChanged;
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnDetachedFromVisualTree(e);
		TerminalScheme.Changed -= OnLookChanged;
	}

	public void Append(IEnumerable<(string, OutputKind)> lines)
	{
		bool atEnd = Scroll >= (double)Count * RowHeight - ViewHeight - RowHeight;
		_rows.AddRange(lines);
		if (_rows.Count > 50000)
		{
			_rows.RemoveRange(0, _rows.Count - 50000);
		}
		if (atEnd)
		{
			CursorRow = (_anchor = Math.Max(0, Count - 1));
			ShowCursor();
		}
		else
		{
			Refresh();
		}
	}

	public void Clear()
	{
		_rows.Clear();
		CursorRow = (_anchor = 0);
		Refresh();
	}

	protected override void DrawRow(DrawingContext g, int index, Rect r)
	{
		var (text, outputKind) = _rows[index];
		if (IsFocused && index >= Math.Min(_anchor, CursorRow) && index <= Math.Max(_anchor, CursorRow))
		{
			g.FillRectangle(Colors.Selection, r);
		}
		IBrush brush = outputKind switch
		{
			OutputKind.Command => Colors.Cursor, 
			OutputKind.Error => Colors.Removed, 
			OutputKind.Result => Colors.Muted, 
			_ => Colors.Ink, 
		};
		Text(g, text.Replace("\t", "    "), new Rect(10.0, r.Y, r.Width - 14.0, r.Height), brush, right: false, mono: true, bold: false, TextSize - 0.5);
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
		int num = RowAt(e.GetPosition(this));
		if (num >= 0)
		{
			CursorRow = num;
			if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
			{
				_anchor = num;
			}
			InvalidateVisual();
		}
	}

	protected override void OnPointerMoved(PointerEventArgs e)
	{
		base.OnPointerMoved(e);
		if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
		{
			int num = RowAt(e.GetPosition(this));
			if (num >= 0)
			{
				CursorRow = num;
				ShowCursor();
			}
		}
	}

	protected override async void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled || Count == 0)
		{
			return;
		}
		int? num = Moved(e.Key);
		if (num.HasValue)
		{
			int anchor = (CursorRow = num.GetValueOrDefault());
			if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
			{
				_anchor = anchor;
			}
			ShowCursor();
		}
		else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.A)
		{
			_anchor = 0;
			CursorRow = Count - 1;
			InvalidateVisual();
		}
		else
		{
			if (e.KeyModifiers != KeyModifiers.Control || e.Key != Key.C)
			{
				return;
			}
			e.Handled = true;
			int count = Math.Min(_anchor, CursorRow);
			string text = string.Join(Environment.NewLine, from r in _rows.Skip(count).Take(Math.Abs(_anchor - CursorRow) + 1)
				select r.Text);
			IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			if (clipboard != null)
			{
				await clipboard.SetTextAsync(text);
			}
		}
		e.Handled = true;
	}
}
