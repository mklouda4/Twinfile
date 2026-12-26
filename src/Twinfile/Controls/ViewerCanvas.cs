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
			long num = LastPageTop();
			if (_top > num)
			{
				_top = num;
			}
		}
		Changed();
	}

	private long LastPageTop()
	{
		return _file.MoveUp(_file.AlignToLine(Math.Max(0L, _file.Length - 1)), Math.Max(0, VisibleLines - 2));
	}

	public void ShowHit(long offset, int length)
	{
		long? hit = offset;
		_hit = hit;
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
		long num = Math.Max(1L, _file?.Length ?? 1);
		_bar.Value = (double)_top / (double)num;
		_bar.ViewportSize = Math.Min(1.0, (double)VisibleLines * 80.0 / (double)num);
		_bar.SmallChange = 1.0 / (double)num;
		_bar.LargeChange = (double)VisibleLines * 80.0 / (double)num;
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
		Palette current = Palette.Current;
		g.FillRectangle(current.Back, new Rect(Bounds.Size));
		if (_file == null)
		{
			return;
		}
		double num = 4.0;
		double num2 = Bounds.Width - 20.0;
		try
		{
			if (_hex)
			{
				byte[] array = _file.Read(_top, (VisibleLines + 1) * 16);
				int num3 = 0;
				while (num3 < array.Length)
				{
					Span<byte> span = array.AsSpan(num3, Math.Min(16, array.Length - num3));
					long? hit = _hit;
					if (hit.HasValue)
					{
						long valueOrDefault = hit.GetValueOrDefault();
						if (valueOrDefault < _top + num3 + 16 && valueOrDefault + _hitLength > _top + num3)
						{
							g.FillRectangle(current.ChangedBack, new Rect(0.0, num, Bounds.Width, LineHeight));
						}
					}
					g.DrawText(Layout(LargeFile.HexRow(_top + num3, span), current.Ink, 0.0), new Point(10.0, num));
					num3 += 16;
					num += LineHeight;
				}
				return;
			}
			foreach (ViewLine item in _file.ReadLines(_top, VisibleLines + 1))
			{
				if (num > Bounds.Height)
				{
					break;
				}
				string text = Clean(item.Text);
				FormattedText formattedText = Layout(text, current.Ink, _wrap ? num2 : 0.0);
				double num4 = Math.Max(LineHeight, formattedText.Height + 2.0);
				long? hit = _hit;
				if (hit.HasValue)
				{
					long valueOrDefault2 = hit.GetValueOrDefault();
					if (valueOrDefault2 >= item.Offset && valueOrDefault2 < item.End)
					{
						g.FillRectangle(current.ChangedBack, new Rect(0.0, num, Bounds.Width, num4));
					}
				}
				g.DrawText(formattedText, new Point(10.0 - _left, num));
				num += num4;
			}
		}
		catch (IOException ex)
		{
			g.DrawText(Layout(L.T("Soubor nejde číst: ") + ex.Message, current.Removed, num2), new Point(10.0, num));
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
