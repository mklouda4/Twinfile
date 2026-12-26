using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;

namespace Twinfile.App.Controls;

public sealed class CompareList : RowCanvas
{
	private const double ActionWidth = 64.0;

	private const double SizeWidth = 74.0;

	private const double DateWidth = 118.0;

	private readonly HashSet<CompareRow> _selected = new HashSet<CompareRow>();

	private int _anchor;

	public List<CompareRow> Rows { get; private set; } = new List<CompareRow>();

	public override int Count => Rows.Count;

	public IReadOnlyList<CompareRow> Targets
	{
		get
		{
			if (_selected.Count <= 0)
			{
				if (Rows.Count <= 0)
				{
					return new List<CompareRow>();
				}
				int num = 1;
				List<CompareRow> list = new List<CompareRow>(num);
				CollectionsMarshal.SetCount(list, num);
				Span<CompareRow> span = CollectionsMarshal.AsSpan(list);
				int index = 0;
				span[index] = Rows[CursorRow];
				return list;
			}
			return Rows.Where(_selected.Contains).ToList();
		}
	}

	private double Half => (Bounds.Width - 64.0) / 2.0;

	public event Action? ActionsChanged;

	public event Action<CompareRow>? Opened;

	public CompareList()
	{
		HeaderHeight = 26.0;
	}

	public void SetRows(List<CompareRow> rows)
	{
		CompareRow compareRow = Rows.ElementAtOrDefault(CursorRow);
		Rows = rows;
		_selected.IntersectWith(rows);
		CursorRow = Math.Max(0, (compareRow != null) ? rows.IndexOf(compareRow) : 0);
		_anchor = CursorRow;
		ShowCursor();
	}

	public void SetAction(SyncAction action)
	{
		foreach (CompareRow target in Targets)
		{
			if (IsPossible(target.Item, action))
			{
				target.Action = action;
			}
		}
		ActionsChanged?.Invoke();
		InvalidateVisual();
	}

	public static bool IsPossible(CompareItem i, SyncAction action)
	{
		bool flag = i.State != CompareState.Error;
		if (flag)
		{
			bool flag2;
			switch (action)
			{
			case SyncAction.CopyToRight:
			case SyncAction.DeleteLeft:
				flag2 = (object)i.Left != null;
				break;
			case SyncAction.CopyToLeft:
			case SyncAction.DeleteRight:
				flag2 = (object)i.Right != null;
				break;
			default:
				flag2 = true;
				break;
			}
			flag = flag2;
		}
		return flag;
	}

	protected override void DrawHeader(DrawingContext g, Rect r)
	{
		g.FillRectangle(Colors.Alternate, r);
		g.DrawLine(new Pen(Colors.Line), r.BottomLeft, r.BottomRight);
		Text(g, L.T("Levá strana"), new Rect(10.0, 0.0, Half, r.Height), Colors.Muted, right: false, mono: false, bold: false, 12.0);
		Text(g, L.T("Akce"), new Rect(Half + 16.0, 0.0, 64.0, r.Height), Colors.Muted, right: false, mono: false, bold: false, 12.0);
		Text(g, L.T("Pravá strana"), new Rect(Half + 64.0 + 10.0, 0.0, Half, r.Height), Colors.Muted, right: false, mono: false, bold: false, 12.0);
	}

	protected override void DrawRow(DrawingContext g, int index, Rect r)
	{
		CompareRow compareRow = Rows[index];
		CompareItem i = compareRow.Item;
		if (_selected.Contains(compareRow))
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
		Side(0.0, left: true);
		Side(Half + 64.0, left: false);
		var (text, brush) = compareRow.Action switch
		{
			SyncAction.CopyToRight => ("→", Colors.Cursor), 
			SyncAction.CopyToLeft => ("←", Colors.Cursor), 
			SyncAction.DeleteLeft => ("× ⟨", Colors.Removed), 
			SyncAction.DeleteRight => ("⟩ ×", Colors.Removed), 
			_ => (i.State switch
			{
				CompareState.Same => "=", 
				CompareState.Error => "!", 
				_ => "≠", 
			}, Colors.Muted), 
		};
		Text(g, text, new Rect(Half + 24.0, r.Y, 44.0, r.Height), brush, right: false, mono: false, bold: true, TextSize + 2.0);
		void Side(double x, bool left)
		{
			FileEntry fileEntry = (left ? i.Left : i.Right);
			if ((object)fileEntry != null)
			{
				IBrush brush2;
				switch (i.State)
				{
				case CompareState.LeftOnly:
				case CompareState.RightOnly:
					brush2 = Colors.Added;
					break;
				case CompareState.LeftNewer:
					brush2 = (left ? Colors.Changed : Colors.Muted);
					break;
				case CompareState.RightNewer:
					brush2 = (left ? Colors.Muted : Colors.Changed);
					break;
				case CompareState.Same:
					brush2 = Colors.Muted;
					break;
				default:
					brush2 = Colors.Removed;
					break;
				}
				IBrush brush3 = brush2;
				double num;
				if (Half > 420.0)
				{
					num = 192.0;
				}
				else
				{
					num = ((Half > 240.0) ? 74.0 : 0.0);
				}
				Text(g, i.RelativePath + (fileEntry.IsDirectory ? "/" : ""), new Rect(x + 10.0, r.Y, Half - num - 16.0, r.Height), brush3);
				if (num > 0.0 && !fileEntry.IsDirectory)
				{
					Text(g, Format.Size(fileEntry.Size), new Rect(x + Half - num, r.Y, 68.0, r.Height), Colors.Muted, right: true);
				}
				if (num > 74.0)
				{
					Text(g, Format.Date(fileEntry.ModifiedUtc), new Rect(x + Half - 118.0 + 6.0, r.Y, 118.0, r.Height), Colors.Muted);
				}
			}
		}
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
		Point position = e.GetPosition(this);
		int num = RowAt(position);
		if (num < 0)
		{
			return;
		}
		bool flag = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		bool flag2 = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		CompareRow row = Rows[num];
		if (!flag && !flag2 && position.X > Half && position.X < Half + 64.0)
		{
			List<SyncAction> list = new SyncAction[3]
			{
				SyncAction.None,
				SyncAction.CopyToRight,
				SyncAction.CopyToLeft
			}.Where((SyncAction a) => IsPossible(row.Item, a)).ToList();
			row.Action = list[(list.IndexOf(row.Action) + 1) % list.Count];
			ActionsChanged?.Invoke();
		}
		else if (flag)
		{
			_selected.Clear();
			for (int num2 = Math.Min(_anchor, num); num2 <= Math.Max(_anchor, num); num2++)
			{
				_selected.Add(Rows[num2]);
			}
		}
		else if (flag2)
		{
			if (!_selected.Remove(row))
			{
				_selected.Add(row);
			}
			_anchor = num;
		}
		else
		{
			_selected.Clear();
			_selected.Add(row);
			_anchor = num;
		}
		CursorRow = num;
		InvalidateVisual();
		if (e.ClickCount == 2 && (!(position.X > Half) || !(position.X < Half + 64.0)))
		{
			Opened?.Invoke(row);
		}
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled || Count == 0)
		{
			return;
		}
		bool flag = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		int? num = Moved(e.Key);
		if (num.HasValue)
		{
			int valueOrDefault = num.GetValueOrDefault();
			_selected.Clear();
			if (!flag)
			{
				_anchor = valueOrDefault;
			}
			for (int i = Math.Min(_anchor, valueOrDefault); i <= Math.Max(_anchor, valueOrDefault); i++)
			{
				_selected.Add(Rows[i]);
			}
			CursorRow = valueOrDefault;
			ShowCursor();
		}
		else
		{
			if (e.Key != Key.A || e.KeyModifiers != KeyModifiers.Control)
			{
				return;
			}
			_selected.UnionWith(Rows);
			InvalidateVisual();
		}
		e.Handled = true;
	}
}
