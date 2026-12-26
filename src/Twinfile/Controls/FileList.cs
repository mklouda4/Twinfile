using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Git;
using Twinfile.Core.Localization;
using Twinfile.Core.Storage;

namespace Twinfile.App.Controls;

public sealed class FileList : RowCanvas
{
	private static readonly Geometry FolderShape = Geometry.Parse("M1,3 L6,3 L7.5,5 L15,5 L15,13.5 L1,13.5 Z");

	private static readonly Geometry FileShape = Geometry.Parse("M3,1 L10,1 L13.5,4.5 L13.5,15 L3,15 Z");

	private static readonly Dictionary<string, IBrush> TypeColors = BuildTypeColors();

	private TabVm? _tab;

	private int _anchor;

	private PointerPressedEventArgs? _press;

	private Point _pressPoint;

	private bool _clearOnRelease;

	private double Zoom => TextSize / 13.0;

	private double SizeWidth => 82.0 * Zoom;

	private double DateWidth => 122.0 * Zoom;

	private double ExtensionWidth => 56.0 * Zoom;

	private double GitWidth => 22.0 * Zoom;

	public bool SelectionFollowsCursor { get; set; }

	public bool IsActivePanel { get; set; }

	public bool QuickSearchActive { get; set; }

	public bool SystemMenuRequested { get; set; }

	public TabVm? Tab
	{
		get
		{
			return _tab;
		}
		set
		{
			if (_tab != null)
			{
				_tab.RowsChanged -= OnRowsChanged;
				_tab.Repaint -= InvalidateVisual;
				_tab.Scroll = Scroll;
			}
			_tab = value;
			if (_tab != null)
			{
				_tab.RowsChanged += OnRowsChanged;
				_tab.Repaint += InvalidateVisual;
				Scroll = _tab.Scroll;
				ShowCursor();
			}
		}
	}

	public override int Count => _tab?.Rows.Length ?? 0;

	public override int CursorRow
	{
		get
		{
			return _tab?.Cursor ?? 0;
		}
		set
		{
			if (_tab != null)
			{
				_tab.Cursor = value;
			}
		}
	}

	public event Action<FileEntry>? Opened;

	public event Action<SortColumn>? SortRequested;

	public event Action<PointerPressedEventArgs>? DragStarted;

	public event Action<string>? Typed;

	public FileList()
	{
		HeaderHeight = 26.0;
	}

	private void OnRowsChanged()
	{
		_anchor = CursorRow;
		ShowCursor();
	}

	private static Dictionary<string, IBrush> BuildTypeColors()
	{
		Dictionary<string, IBrush> map = new Dictionary<string, IBrush>(StringComparer.OrdinalIgnoreCase);
		Add("#8C6BC8", "cs csproj sln slnx razor js ts tsx jsx py rs go java html css xaml axaml sql ps1 sh");
		Add("#4A8FD6", "txt md log doc docx rtf odt json xml yaml yml ini config");
		Add("#3D9B5B", "xls xlsx csv ods");
		Add("#D0554A", "pdf ppt pptx");
		Add("#C98A1B", "zip 7z rar tar gz tgz jar nupkg iso");
		Add("#CF5C9B", "png jpg jpeg gif webp svg bmp ico heic mp4 mkv avi mov mp3 wav flac");
		Add("#6E7C8A", "exe dll msi so bin");
		return map;
		void Add(string color, string extensions)
		{
			IImmutableBrush value = new SolidColorBrush(Color.Parse(color)).ToImmutable();
			string[] array = extensions.Split(' ');
			foreach (string text in array)
			{
				map["." + text] = value;
			}
		}
	}

	public static IBrush TagBrush(TagColor tag)
	{
		return new SolidColorBrush(Color.Parse(tag switch
		{
			TagColor.Red => "#E5484D", 
			TagColor.Orange => "#F08A24", 
			TagColor.Yellow => "#E7C222", 
			TagColor.Green => "#3FAE5A", 
			TagColor.Blue => "#3E8BE4", 
			TagColor.Purple => "#9A63D8", 
			_ => "#8A949E", 
		})).ToImmutable();
	}

	private (double Extension, double Size, double Date, double Git) Columns()
	{
		double width = Bounds.Width;
		double num = ((_tab?.Git == null) ? 0.0 : GitWidth);
		double num2 = width - 8.0;
		double num3 = ((width > 380.0) ? (num2 - DateWidth) : num2);
		double num4 = num3 - SizeWidth;
		double num5 = ((width > 520.0) ? (num4 - ExtensionWidth) : num4);
		return (Extension: num5, Size: num4, Date: num3, Git: num5 - num);
	}

	protected override void DrawHeader(DrawingContext g, Rect r)
	{
		(double, double, double, double) tuple = Columns();
		g.FillRectangle(Colors.Alternate, r);
		g.DrawLine(new Pen(Colors.Line), r.BottomLeft, r.BottomRight);
		Head(L.T("Jméno"), 32.0, tuple.Item4, SortColumn.Name);
		Head(L.T("Typ"), tuple.Item1, tuple.Item2, SortColumn.Extension);
		Head(L.T("Velikost"), tuple.Item2, tuple.Item3, SortColumn.Size, alignRight: true);
		Head(L.T("Změněno"), tuple.Item3 + 8.0, Bounds.Width, SortColumn.Date);
		void Head(string text, double x, double right, SortColumn column, bool alignRight = false)
		{
			if (!(right - x < 8.0))
			{
				TabVm? tab = _tab;
				string text2;
				if (tab == null || tab.Sort != column)
				{
					text2 = "";
				}
				else
				{
					text2 = (_tab.Descending ? " ↓" : " ↑");
				}
				Text(g, text + text2, new Rect(x, r.Y, right - x - 8.0, r.Height), Colors.Muted, alignRight, mono: false, bold: false, 12.0);
			}
		}
	}

	protected override void DrawRow(DrawingContext g, int index, Rect r)
	{
		TabVm tab = _tab;
		FileEntry fileEntry = tab.Rows[index];
		bool flag = tab.Selected.Contains(fileEntry.Name);
		(double, double, double, double) tuple = Columns();
		if (flag)
		{
			g.FillRectangle(Colors.Selection, r);
		}
		else if (index % 2 == 1)
		{
			g.FillRectangle(Colors.Alternate, r);
		}
		if (index == tab.Cursor && (IsActivePanel || IsFocused))
		{
			g.DrawRectangle(new Pen(Colors.Cursor, 1.5), r.Deflate(1.0), 3f);
		}
		using (g.PushTransform(Matrix.CreateTranslation(9.0, r.Y + (r.Height - 16.0) / 2.0)))
		{
			IBrush brush = (fileEntry.IsDirectory ? Colors.Folder : (TypeColors.GetValueOrDefault(Path.GetExtension(fileEntry.Name)) ?? Colors.Muted));
			using (g.PushOpacity(fileEntry.IsHidden ? 0.45 : 1.0))
			{
				g.DrawGeometry(fileEntry.IsDirectory ? brush : null, new Pen(brush, 1.4), fileEntry.IsDirectory ? FolderShape : FileShape);
			}
		}
		double num = 32.0;
		TagColor? tagColor = tab.TagOf(fileEntry);
		if (tagColor.HasValue)
		{
			TagColor valueOrDefault = tagColor.GetValueOrDefault();
			g.DrawEllipse(TagBrush(valueOrDefault), null, new Point(num + 5.0, r.Center.Y), 4.5, 4.5);
			num += 15.0;
		}
		IBrush brush2;
		if (flag && !SelectionFollowsCursor)
		{
			brush2 = Colors.Marked;
		}
		else
		{
			brush2 = (fileEntry.IsHidden ? Colors.Muted : Colors.Ink);
		}
		Text(g, fileEntry.Name, new Rect(num, r.Y, tuple.Item4 - num - 6.0, r.Height), brush2, right: false, mono: false, flag && !SelectionFollowsCursor);
		(string, IBrush) tuple2;
		string text;
		IBrush brush3;
		switch (tab.Git?.For(fileEntry.Path, fileEntry.IsDirectory) ?? GitState.None)
		{
		case GitState.Untracked:
			tuple2 = ("?", Colors.Muted);
			goto IL_03a7;
		case GitState.Added:
			tuple2 = ("A", Colors.Added);
			goto IL_03a7;
		case GitState.Renamed:
			tuple2 = ("R", Colors.Added);
			goto IL_03a7;
		case GitState.Deleted:
			tuple2 = ("D", Colors.Removed);
			goto IL_03a7;
		case GitState.Conflicted:
			tuple2 = ("!", Colors.Removed);
			goto IL_03a7;
		default:
			tuple2 = (fileEntry.IsDirectory ? "•" : "M", Colors.Changed);
			goto IL_03a7;
		case GitState.None:
			break;
			IL_03a7:
			(text, brush3) = tuple2;
			Text(g, text, new Rect(tuple.Item4, r.Y, GitWidth, r.Height), brush3, right: false, mono: false, bold: true);
			break;
		}
		if (tuple.Item2 - tuple.Item1 > 8.0 && !fileEntry.IsDirectory)
		{
			Text(g, Path.GetExtension(fileEntry.Name).TrimStart('.'), new Rect(tuple.Item1, r.Y, ExtensionWidth - 8.0, r.Height), Colors.Muted);
		}
		Text(g, fileEntry.IsDirectory ? "" : Format.Size(fileEntry.Size), new Rect(tuple.Item2, r.Y, SizeWidth - 8.0, r.Height), Colors.Muted, right: true);
		if (Bounds.Width - tuple.Item3 > 20.0)
		{
			Text(g, Format.Date(fileEntry.ModifiedUtc), new Rect(tuple.Item3 + 8.0, r.Y, DateWidth - 8.0, r.Height), Colors.Muted);
		}
	}

	private void SelectRange(int from, int to, bool keep)
	{
		if (!keep)
		{
			_tab.Selected.Clear();
		}
		for (int i = Math.Min(from, to); i <= Math.Max(from, to) && i < Count; i++)
		{
			_tab.Selected.Add(_tab.Rows[i].Name);
		}
	}

	public void MoveTo(int row)
	{
		int anchor = (CursorRow = row);
		_anchor = anchor;
		if (SelectionFollowsCursor)
		{
			SelectRange(row, row, keep: false);
		}
		_tab.SelectionChanged();
		ShowCursor();
	}

	private void Toggle(int i)
	{
		string name = _tab.Rows[i].Name;
		if (!_tab.Selected.Remove(name))
		{
			_tab.Selected.Add(name);
		}
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
		if (_tab == null)
		{
			return;
		}
		PointerPoint currentPoint = e.GetCurrentPoint(this);
		if (currentPoint.Position.Y < HeaderHeight)
		{
			(double, double, double, double) tuple = Columns();
			double x = currentPoint.Position.X;
			SortRequested?.Invoke((x >= tuple.Item3) ? SortColumn.Date : ((x >= tuple.Item2) ? SortColumn.Size : ((x >= tuple.Item1) ? SortColumn.Extension : SortColumn.Name)));
			return;
		}
		int num = RowAt(currentPoint.Position);
		if (num < 0)
		{
			if (SelectionFollowsCursor)
			{
				_tab.Selected.Clear();
				_tab.SelectionChanged();
			}
			return;
		}
		SystemMenuRequested = currentPoint.Properties.IsRightButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		bool flag = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !SystemMenuRequested;
		bool flag2 = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		bool flag3 = _tab.Selected.Contains(_tab.Rows[num].Name);
		_clearOnRelease = false;
		if (flag)
		{
			SelectRange(_anchor, num, flag2);
		}
		else if (flag2)
		{
			Toggle(num);
			_anchor = num;
		}
		else
		{
			_anchor = num;
			if (flag3)
			{
				_clearOnRelease = currentPoint.Properties.IsLeftButtonPressed;
			}
			else
			{
				_tab.Selected.Clear();
				if (SelectionFollowsCursor)
				{
					_tab.Selected.Add(_tab.Rows[num].Name);
				}
			}
		}
		CursorRow = num;
		_tab.SelectionChanged();
		ShowCursor();
		if (currentPoint.Properties.IsLeftButtonPressed)
		{
			if (e.ClickCount == 2 && !flag && !flag2)
			{
				Opened?.Invoke(_tab.Rows[num]);
				return;
			}
			_press = e;
			_pressPoint = currentPoint.Position;
		}
	}

	protected override void OnPointerMoved(PointerEventArgs e)
	{
		base.OnPointerMoved(e);
		if (_press != null)
		{
			Point point = e.GetPosition(this) - _pressPoint;
			if (!(Math.Abs(point.X) + Math.Abs(point.Y) < 8.0))
			{
				PointerPressedEventArgs press = _press;
				_press = null;
				_clearOnRelease = false;
				DragStarted?.Invoke(press);
			}
		}
	}

	protected override void OnPointerReleased(PointerReleasedEventArgs e)
	{
		base.OnPointerReleased(e);
		_press = null;
		if (!_clearOnRelease || _tab == null)
		{
			return;
		}
		_clearOnRelease = false;
		_tab.Selected.Clear();
		if (SelectionFollowsCursor)
		{
			FileEntry current = _tab.Current;
			if ((object)current != null)
			{
				_tab.Selected.Add(current.Name);
			}
		}
		_tab.SelectionChanged();
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled || _tab == null)
		{
			return;
		}
		bool flag = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		KeyModifiers keyModifiers = e.KeyModifiers;
		bool flag2 = ((keyModifiers == KeyModifiers.None || keyModifiers == KeyModifiers.Shift) ? true : false);
		bool flag3 = flag2;
		if (flag3)
		{
			int? num = Moved(e.Key);
			if (num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				if (flag)
				{
					if (SelectionFollowsCursor)
					{
						SelectRange(_anchor, valueOrDefault, keep: false);
					}
					else
					{
						SelectRange(CursorRow, valueOrDefault, keep: true);
					}
				}
				else
				{
					_anchor = valueOrDefault;
					if (SelectionFollowsCursor && Count > 0)
					{
						SelectRange(valueOrDefault, valueOrDefault, keep: false);
					}
				}
				CursorRow = valueOrDefault;
				goto IL_0188;
			}
		}
		if (((e.Key == Key.Space) & flag3) && QuickSearchActive)
		{
			return;
		}
		if (((e.Key == Key.Insert) & flag3) || (e.Key == Key.Space && (flag3 || e.KeyModifiers == KeyModifiers.Control)))
		{
			if (Count == 0)
			{
				return;
			}
			Toggle(CursorRow);
			if (e.Key == Key.Insert)
			{
				CursorRow = Math.Min(CursorRow + 1, Count - 1);
			}
		}
		else if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control)
		{
			SelectRange(0, Count - 1, keep: false);
		}
		else
		{
			if (e.Key != Key.Multiply)
			{
				return;
			}
			for (int i = 0; i < Count; i++)
			{
				Toggle(i);
			}
		}
		goto IL_0188;
		IL_0188:
		e.Handled = true;
		_tab.SelectionChanged();
		ShowCursor();
	}

	protected override void OnTextInput(TextInputEventArgs e)
	{
		base.OnTextInput(e);
		if (!string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]) && !(e.Text == "*") && (!(e.Text == " ") || QuickSearchActive))
		{
			Typed?.Invoke(e.Text);
			e.Handled = true;
		}
	}

	public FileEntry? FolderAt(Point p)
	{
		int num = RowAt(p);
		if (num < 0 || !_tab.Rows[num].IsDirectory)
		{
			return null;
		}
		return _tab.Rows[num];
	}
}
