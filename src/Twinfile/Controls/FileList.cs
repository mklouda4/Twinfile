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
			foreach (string extension in extensions.Split(' '))
			{
				map["." + extension] = value;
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
		double right = width - 8.0;
		double date = width > 380.0 ? right - DateWidth : right;
		double size = date - SizeWidth;
		double extension = width > 520.0 ? size - ExtensionWidth : size;
		return (extension, size, date, extension - (_tab?.Git == null ? 0.0 : GitWidth));
	}

	protected override void DrawHeader(DrawingContext g, Rect r)
	{
		var columns = Columns();
		g.FillRectangle(Colors.Alternate, r);
		g.DrawLine(new Pen(Colors.Line), r.BottomLeft, r.BottomRight);
		Head(L.T("Jméno"), 32.0, columns.Git, SortColumn.Name);
		Head(L.T("Typ"), columns.Extension, columns.Size, SortColumn.Extension);
		Head(L.T("Velikost"), columns.Size, columns.Date, SortColumn.Size, alignRight: true);
		Head(L.T("Změněno"), columns.Date + 8.0, Bounds.Width, SortColumn.Date);
		void Head(string text, double x, double right, SortColumn column, bool alignRight = false)
		{
			if (!(right - x < 8.0))
			{
				string arrow = _tab?.Sort != column ? "" : _tab.Descending ? " ↓" : " ↑";
				Text(g, text + arrow, new Rect(x, r.Y, right - x - 8.0, r.Height), Colors.Muted, alignRight, mono: false, bold: false, 12.0);
			}
		}
	}

	protected override void DrawRow(DrawingContext g, int index, Rect r)
	{
		TabVm tab = _tab!;
		FileEntry entry = tab.Rows[index];
		bool selected = tab.Selected.Contains(entry.Name);
		var columns = Columns();
		if (selected)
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
			IBrush brush = (entry.IsDirectory ? Colors.Folder : (TypeColors.GetValueOrDefault(Path.GetExtension(entry.Name)) ?? Colors.Muted));
			using (g.PushOpacity(entry.IsHidden ? 0.45 : 1.0))
			{
				g.DrawGeometry(entry.IsDirectory ? brush : null, new Pen(brush, 1.4), entry.IsDirectory ? FolderShape : FileShape);
			}
		}
		double x = 32.0;
		if (tab.TagOf(entry) is { } tag)
		{
			g.DrawEllipse(TagBrush(tag), null, new Point(x + 5.0, r.Center.Y), 4.5, 4.5);
			x += 15.0;
		}
		bool marked = selected && !SelectionFollowsCursor;
		IBrush nameBrush = marked ? Colors.Marked : entry.IsHidden ? Colors.Muted : Colors.Ink;
		Text(g, entry.Name, new Rect(x, r.Y, columns.Git - x - 6.0, r.Height), nameBrush, right: false, mono: false, marked);
		GitState state = tab.Git?.For(entry.Path, entry.IsDirectory) ?? GitState.None;
		if (state != GitState.None)
		{
			(string mark, IBrush markBrush) = state switch
			{
				GitState.Untracked => ("?", Colors.Muted),
				GitState.Added => ("A", Colors.Added),
				GitState.Renamed => ("R", Colors.Added),
				GitState.Deleted => ("D", Colors.Removed),
				GitState.Conflicted => ("!", Colors.Removed),
				_ => (entry.IsDirectory ? "•" : "M", Colors.Changed)
			};
			Text(g, mark, new Rect(columns.Git, r.Y, GitWidth, r.Height), markBrush, right: false, mono: false, bold: true);
		}
		if (columns.Size - columns.Extension > 8.0 && !entry.IsDirectory)
		{
			Text(g, Path.GetExtension(entry.Name).TrimStart('.'), new Rect(columns.Extension, r.Y, ExtensionWidth - 8.0, r.Height), Colors.Muted);
		}
		Text(g, entry.IsDirectory ? tab.FolderSizeText(entry) : Format.Size(entry.Size), new Rect(columns.Size, r.Y, SizeWidth - 8.0, r.Height), Colors.Muted, right: true);
		if (Bounds.Width - columns.Date > 20.0)
		{
			Text(g, Format.Date(entry.ModifiedUtc), new Rect(columns.Date + 8.0, r.Y, DateWidth - 8.0, r.Height), Colors.Muted);
		}
	}

	private void SelectRange(int from, int to, bool keep)
	{
		if (_tab == null)
		{
			return;
		}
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
		CursorRow = row;
		_anchor = row;
		if (SelectionFollowsCursor)
		{
			SelectRange(row, row, keep: false);
		}
		_tab?.SelectionChanged();
		ShowCursor();
	}

	private void Toggle(int i)
	{
		TabVm tab = _tab!;
		string name = tab.Rows[i].Name;
		if (!tab.Selected.Remove(name))
		{
			tab.Selected.Add(name);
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
		PointerPoint point = e.GetCurrentPoint(this);
		if (point.Position.Y < HeaderHeight)
		{
			var columns = Columns();
			double x = point.Position.X;
			SortRequested?.Invoke(x >= columns.Date ? SortColumn.Date : x >= columns.Size ? SortColumn.Size : x >= columns.Extension ? SortColumn.Extension : SortColumn.Name);
			return;
		}
		int row = RowAt(point.Position);
		if (row < 0)
		{
			if (SelectionFollowsCursor)
			{
				_tab.Selected.Clear();
				_tab.SelectionChanged();
			}
			return;
		}
		SystemMenuRequested = point.Properties.IsRightButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !SystemMenuRequested;
		bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		bool wasSelected = _tab.Selected.Contains(_tab.Rows[row].Name);
		_clearOnRelease = false;
		if (shift)
		{
			SelectRange(_anchor, row, control);
		}
		else if (control)
		{
			Toggle(row);
			_anchor = row;
		}
		else
		{
			_anchor = row;
			if (wasSelected)
			{
				_clearOnRelease = point.Properties.IsLeftButtonPressed;
			}
			else
			{
				_tab.Selected.Clear();
				if (SelectionFollowsCursor)
				{
					_tab.Selected.Add(_tab.Rows[row].Name);
				}
			}
		}
		CursorRow = row;
		_tab.SelectionChanged();
		ShowCursor();
		if (point.Properties.IsLeftButtonPressed)
		{
			if (e.ClickCount == 2 && !shift && !control)
			{
				Opened?.Invoke(_tab.Rows[row]);
				return;
			}
			_press = e;
			_pressPoint = point.Position;
		}
	}

	protected override void OnPointerMoved(PointerEventArgs e)
	{
		base.OnPointerMoved(e);
		if (_press != null)
		{
			Point point = e.GetPosition(this) - _pressPoint;
			if (Math.Abs(point.X) + Math.Abs(point.Y) >= 8.0)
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
			FileEntry? current = _tab.Current;
			if (current is not null)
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
		bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		bool plain = e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift;
		if (plain && Moved(e.Key) is { } row)
		{
			if (!shift)
			{
				_anchor = row;
				if (SelectionFollowsCursor && Count > 0)
				{
					SelectRange(row, row, keep: false);
				}
			}
			else if (SelectionFollowsCursor)
			{
				SelectRange(_anchor, row, keep: false);
			}
			else
			{
				SelectRange(CursorRow, row, keep: true);
			}
			CursorRow = row;
		}
		else if (e.Key == Key.Space && plain && QuickSearchActive)
		{
			return;
		}
		else if ((e.Key == Key.Insert && plain) || (e.Key == Key.Space && (plain || e.KeyModifiers == KeyModifiers.Control)))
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
		e.Handled = true;
		_tab.SelectionChanged();
		ShowCursor();
	}

	protected override void OnTextInput(TextInputEventArgs e)
	{
		base.OnTextInput(e);
		if (!string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]) && e.Text != "*" && (e.Text != " " || QuickSearchActive))
		{
			Typed?.Invoke(e.Text);
			e.Handled = true;
		}
	}

	public FileEntry? FolderAt(Point p)
	{
		int row = RowAt(p);
		return row >= 0 && _tab?.Rows[row] is { IsDirectory: true } folder ? folder : null;
	}
}
