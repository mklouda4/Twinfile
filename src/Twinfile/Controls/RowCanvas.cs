using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Twinfile.App.Services;

namespace Twinfile.App.Controls;

public abstract class RowCanvas : Control
{
	public static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");

	private readonly ScrollBar _bar;

	private readonly Dictionary<(string, double, IBrush, bool, bool), FormattedText> _texts = new Dictionary<(string, double, IBrush, bool, bool), FormattedText>();

	private bool _updating;

	private double _scroll;

	public static double FontSizeSetting { get; set; } = 13.0;

	public double RowHeight { get; private set; } = 24.0;

	protected double BaseRowHeight { get; init; } = 24.0;

	protected double TextSize { get; private set; } = 13.0;

	public double HeaderHeight { get; init; }

	protected virtual Palette Colors => Palette.Current;

	public abstract int Count { get; }

	public virtual int CursorRow { get; set; }

	protected double ViewHeight => Math.Max(0.0, Bounds.Height - HeaderHeight);

	protected int PageRows => Math.Max(1, (int)(ViewHeight / RowHeight) - 1);

	private double MaxScroll => Math.Max(0.0, (double)Count * RowHeight - ViewHeight);

	public double Scroll
	{
		get
		{
			return _scroll;
		}
		set
		{
			_scroll = Math.Clamp(value, 0.0, MaxScroll);
			UpdateBar();
			InvalidateVisual();
		}
	}

	protected RowCanvas()
	{
		Focusable = true;
		ClipToBounds = true;
		_bar = new ScrollBar
		{
			Orientation = Orientation.Vertical,
			AllowAutoHide = false
		};
		_bar.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if (e.Property == RangeBase.ValueProperty && !_updating)
			{
				Scroll = _bar.Value;
			}
		};
	}

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		ColorTheme.Changed += OnLookChanged;
		OnLookChanged();
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnDetachedFromVisualTree(e);
		ColorTheme.Changed -= OnLookChanged;
	}

	protected virtual void OnLookChanged()
	{
		_texts.Clear();
		TextSize = FontSizeSetting;
		RowHeight = Math.Round(BaseRowHeight + (FontSizeSetting - 13.0) * 1.6);
		ShowCursor();
	}

	protected abstract void DrawRow(DrawingContext g, int index, Rect r);

	protected virtual void DrawHeader(DrawingContext g, Rect r)
	{
	}

	private void UpdateBar()
	{
		_updating = true;
		_bar.Maximum = MaxScroll;
		_bar.ViewportSize = ViewHeight;
		_bar.SmallChange = RowHeight;
		_bar.LargeChange = ViewHeight;
		_bar.Value = _scroll;
		_bar.Opacity = ((MaxScroll > 0.0) ? 1 : 0);
		_bar.IsEnabled = MaxScroll > 0.0;
		_updating = false;
	}

	public void Refresh()
	{
		Scroll = _scroll;
	}

	public void ShowCursor()
	{
		double num = (double)CursorRow * RowHeight;
		if (num < _scroll)
		{
			Scroll = num;
		}
		else if (num + RowHeight > _scroll + ViewHeight)
		{
			Scroll = num + RowHeight - ViewHeight;
		}
		else
		{
			Refresh();
		}
	}

	protected override void OnSizeChanged(SizeChangedEventArgs e)
	{
		base.OnSizeChanged(e);
		Refresh();
	}

	protected override void OnGotFocus(FocusChangedEventArgs e)
	{
		base.OnGotFocus(e);
		InvalidateVisual();
	}

	protected override void OnLostFocus(FocusChangedEventArgs e)
	{
		base.OnLostFocus(e);
		InvalidateVisual();
	}

	protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
	{
		Scroll -= e.Delta.Y * RowHeight * 3.0;
		e.Handled = true;
	}

	protected int RowAt(Point p)
	{
		if (p.Y < HeaderHeight)
		{
			return -1;
		}
		int num = (int)((p.Y - HeaderHeight + _scroll) / RowHeight);
		if (num >= Count)
		{
			return -1;
		}
		return num;
	}

	protected int? Moved(Key key)
	{
		int? num = key switch
		{
			Key.Up => (int?)(CursorRow - 1), 
			Key.Down => CursorRow + 1, 
			Key.PageUp => CursorRow - PageRows, 
			Key.PageDown => CursorRow + PageRows, 
			Key.Home => 0, 
			Key.End => Count - 1, 
			_ => null, 
		};
		if (num.HasValue)
		{
			int valueOrDefault = num.GetValueOrDefault();
			return Math.Clamp(valueOrDefault, 0, Math.Max(0, Count - 1));
		}
		return null;
	}

	public override void Render(DrawingContext g)
	{
		g.FillRectangle(Colors.Back, new Rect(Bounds.Size));
		using (g.PushClip(new Rect(0.0, HeaderHeight, Bounds.Width, ViewHeight)))
		{
			for (int i = (int)(_scroll / RowHeight); i < Count; i++)
			{
				double num = HeaderHeight + (double)i * RowHeight - _scroll;
				if (num > Bounds.Height)
				{
					break;
				}
				DrawRow(g, i, new Rect(0.0, Math.Round(num), Bounds.Width, RowHeight));
			}
		}
		if (HeaderHeight > 0.0)
		{
			DrawHeader(g, new Rect(0.0, 0.0, Bounds.Width, HeaderHeight));
		}
	}

	protected void Text(DrawingContext g, string text, Rect r, IBrush brush, bool right = false, bool mono = false, bool bold = false, double size = 0.0)
	{
		if (text.Length == 0 || r.Width < 4.0)
		{
			return;
		}
		if (size == 0.0)
		{
			size = TextSize;
		}
		if (text.Length > 2000)
		{
			text = text.Substring(0, 2000);
		}
		(string, double, IBrush, bool, bool) key = (text, size, brush, mono, bold);
		if (!_texts.TryGetValue(key, out FormattedText value))
		{
			if (_texts.Count > 2000)
			{
				_texts.Clear();
			}
			Typeface typeface = new Typeface(mono ? Mono : FontFamily.Default, FontStyle.Normal, bold ? FontWeight.DemiBold : FontWeight.Normal);
			value = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, brush)
			{
				MaxLineCount = 1,
				Trimming = (mono ? TextTrimming.None : TextTrimming.CharacterEllipsis)
			};
			_texts[key] = value;
		}
		if (!mono)
		{
			value.MaxTextWidth = r.Width;
		}
		double x = (right ? (r.Right - Math.Min(value.Width, r.Width)) : r.X);
		using (g.PushClip(r))
		{
			g.DrawText(value, new Point(x, r.Y + (r.Height - value.Height) / 2.0));
		}
	}

	public Control WithScrollBar()
	{
		Grid grid = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("*,Auto")
		};
		Grid.SetColumn(_bar, 1);
		grid.Children.Add(this);
		grid.Children.Add(_bar);
		return grid;
	}
}
