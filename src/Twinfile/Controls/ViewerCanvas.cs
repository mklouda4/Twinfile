using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.Core.Localization;
using Twinfile.Core.Viewing;

namespace Twinfile.App.Controls;

public sealed class ViewerCanvas : Control
{
	private readonly ScrollBar _bar = new ScrollBar
	{
		Orientation = Orientation.Vertical,
		AllowAutoHide = false,
		Minimum = 0.0,
		Maximum = 1.0
	};

	private LargeFile? _file;

	private long _top;

	private double _left;

	private bool _updating;

	private bool _hex;

	private bool _wrap = true;

	private long? _hit;

	private int _hitLength;

	private static double FontSize => RowCanvas.FontSizeSetting;

	private static double LineHeight => Math.Round(FontSize * 1.46);

	public long Top => _top;

	public long? Hit => _hit;

	public LargeFile? File
	{
		get
		{
			return _file;
		}
		set
		{
			_file = value;
			_top = 0L;
			Changed();
		}
	}

	public bool Hex
	{
		get
		{
			return _hex;
		}
		set
		{
			_hex = value;
			GoTo(_top);
		}
	}

	public bool Wrap
	{
		get
		{
			return _wrap;
		}
		set
		{
			_wrap = value;
			_left = 0.0;
			Changed();
		}
	}

	private int VisibleLines => Math.Max(1, (int)(Bounds.Height / LineHeight));

	public event Action? PositionChanged;

	public ViewerCanvas()
	{
		Focusable = true;
		ClipToBounds = true;
		_bar.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if (e.Property == RangeBase.ValueProperty && !_updating)
			{
				GoTo((long)(_bar.Value * (double)(_file?.Length ?? 0)));
			}
		};
	}

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		ColorTheme.Changed += InvalidateVisual;
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnDetachedFromVisualTree(e);
		ColorTheme.Changed -= InvalidateVisual;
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

	public void GoTo(long offset)
	{
		if (_file == null)
		{
			return;
		}
		offset = Math.Clamp(offset, 0L, Math.Max(0L, _file.Length - 1));
		if (_hex)
		{
			_top = Math.Min(offset / 16 * 16, Math.Max(0L, (_file.Length + 15) / 16 - VisibleLines) * 16);
		}
		else
		{
			_top = _file.AlignToLine(offset);
			_top = Math.Min(_top, LastPageTop(_file));
		}
		Changed();
	}

	private long LastPageTop(LargeFile file)
	{
		return file.MoveUp(file.AlignToLine(Math.Max(0L, file.Length - 1)), Math.Max(0, VisibleLines - 2));
	}

	public void ShowHit(long offset, int length)
	{
		if (_file == null)
		{
			return;
		}
		_hit = offset;
		_hitLength = length;
		GoTo(_hex ? (offset - 64) : _file.MoveUp(_file.AlignToLine(offset), 4));
	}

	private void Move(int lines)
	{
		if (_file != null)
		{
			if (_hex)
			{
				GoTo(_top + (long)lines * 16L);
			}
			else if (lines < 0)
			{
				_top = _file.MoveUp(_top, -lines);
				Changed();
			}
			else
			{
				GoTo(_file.MoveDown(_top, lines));
			}
		}
	}

	private void Changed()
	{
		_updating = true;
		long length = Math.Max(1L, _file?.Length ?? 1);
		_bar.Value = (double)_top / (double)length;
		_bar.ViewportSize = Math.Min(1.0, (double)VisibleLines * 80.0 / (double)length);
		_bar.SmallChange = 1.0 / (double)length;
		_bar.LargeChange = (double)VisibleLines * 80.0 / (double)length;
		_updating = false;
		PositionChanged?.Invoke();
		InvalidateVisual();
	}

	protected override void OnSizeChanged(SizeChangedEventArgs e)
	{
		base.OnSizeChanged(e);
		Changed();
	}

	private FormattedText Layout(string text, IBrush brush, double width)
	{
		FormattedText formattedText = new FormattedText((text.Length == 0) ? " " : text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(RowCanvas.Mono), FontSize, brush);
		if (width > 0.0)
		{
			formattedText.MaxTextWidth = width;
		}
		return formattedText;
	}

	public override void Render(DrawingContext g)
	{
		Palette colors = Palette.Current;
		g.FillRectangle(colors.Back, new Rect(Bounds.Size));
		if (_file == null)
		{
			return;
		}
		double y = 4.0;
		double width = Bounds.Width - 20.0;
		try
		{
			if (_hex)
			{
				byte[] bytes = _file.Read(_top, (VisibleLines + 1) * 16);
				int start = 0;
				while (start < bytes.Length)
				{
					Span<byte> row = bytes.AsSpan(start, Math.Min(16, bytes.Length - start));
					if (_hit is { } hit && hit < _top + start + 16 && hit + _hitLength > _top + start)
					{
						g.FillRectangle(colors.ChangedBack, new Rect(0.0, y, Bounds.Width, LineHeight));
					}
					g.DrawText(Layout(LargeFile.HexRow(_top + start, row), colors.Ink, 0.0), new Point(10.0, y));
					start += 16;
					y += LineHeight;
				}
				return;
			}
			foreach (ViewLine line in _file.ReadLines(_top, VisibleLines + 1))
			{
				if (y > Bounds.Height)
				{
					break;
				}
				string text = Clean(line.Text);
				FormattedText layout = Layout(text, colors.Ink, _wrap ? width : 0.0);
				double height = Math.Max(LineHeight, layout.Height + 2.0);
				if (_hit is { } hit && hit >= line.Offset && hit < line.End)
				{
					g.FillRectangle(colors.ChangedBack, new Rect(0.0, y, Bounds.Width, height));
				}
				g.DrawText(layout, new Point(10.0 - _left, y));
				y += height;
			}
		}
		catch (IOException ex)
		{
			g.DrawText(Layout(L.T("Soubor nejde číst: ") + ex.Message, colors.Removed, width), new Point(10.0, y));
		}
	}

	private static string Clean(string text)
	{
		text = text.Replace("\t", "    ");
		if (!text.Any(char.IsControl))
		{
			return text;
		}
		return string.Concat(text.Select((char c) => (!char.IsControl(c)) ? c : '·'));
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
	}

	protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
	{
		Move((int)Math.Round((0.0 - e.Delta.Y) * 3.0));
		e.Handled = true;
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled || _file == null)
		{
			return;
		}
		switch (e.Key)
		{
		default:
			return;
		case Key.Down:
			Move(1);
			break;
		case Key.Up:
			Move(-1);
			break;
		case Key.Space:
		case Key.PageDown:
			Move(VisibleLines - 1);
			break;
		case Key.PageUp:
			Move(1 - VisibleLines);
			break;
		case Key.Home:
			GoTo(0L);
			break;
		case Key.End:
			GoTo(_file.Length);
			break;
		case Key.Right:
			if (!_wrap && !_hex)
			{
				_left += 60.0;
				InvalidateVisual();
				break;
			}
			return;
		case Key.Left:
			if (!_wrap && !_hex)
			{
				_left = Math.Max(0.0, _left - 60.0);
				InvalidateVisual();
				break;
			}
			return;
		}
		e.Handled = true;
	}
}
