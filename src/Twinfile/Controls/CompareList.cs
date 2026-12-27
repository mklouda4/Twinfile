using System;
using System.Collections.Generic;
using System.Linq;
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
			if (_selected.Count > 0)
			{
				return Rows.Where(_selected.Contains).ToList();
			}
			return Rows.Count > 0 ? [Rows[CursorRow]] : [];
		}
	}

	private double Half => (Bounds.Width - ActionWidth) / 2.0;

	public event Action? ActionsChanged;

	public event Action<CompareRow>? Opened;

	public CompareList()
	{
		HeaderHeight = 26.0;
	}

	public void SetRows(List<CompareRow> rows)
	{
		CompareRow? current = Rows.ElementAtOrDefault(CursorRow);
		Rows = rows;
		_selected.IntersectWith(rows);
		CursorRow = Math.Max(0, (current != null) ? rows.IndexOf(current) : 0);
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
		return i.State != CompareState.Error && action switch
		{
			SyncAction.CopyToRight or SyncAction.DeleteLeft => i.Left is not null,
			SyncAction.CopyToLeft or SyncAction.DeleteRight => i.Right is not null,
			_ => true
		};
	}

	protected override void DrawHeader(DrawingContext g, Rect r)
	{
		g.FillRectangle(Colors.Alternate, r);
		g.DrawLine(new Pen(Colors.Line), r.BottomLeft, r.BottomRight);
		Text(g, L.T("Levá strana"), new Rect(10.0, 0.0, Half, r.Height), Colors.Muted, right: false, mono: false, bold: false, 12.0);
		Text(g, L.T("Akce"), new Rect(Half + 16.0, 0.0, ActionWidth, r.Height), Colors.Muted, right: false, mono: false, bold: false, 12.0);
		Text(g, L.T("Pravá strana"), new Rect(Half + ActionWidth + 10.0, 0.0, Half, r.Height), Colors.Muted, right: false, mono: false, bold: false, 12.0);
	}

	protected override void DrawRow(DrawingContext g, int index, Rect r)
	{
		CompareRow row = Rows[index];
		CompareItem i = row.Item;
		if (_selected.Contains(row))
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
		Side(Half + ActionWidth, left: false);
		var (text, brush) = row.Action switch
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
			FileEntry? fileEntry = (left ? i.Left : i.Right);
			if (fileEntry is not null)
			{
				IBrush nameBrush = i.State switch
				{
					CompareState.LeftOnly or CompareState.RightOnly => Colors.Added,
					CompareState.LeftNewer => left ? Colors.Changed : Colors.Muted,
					CompareState.RightNewer => left ? Colors.Muted : Colors.Changed,
					CompareState.Same => Colors.Muted,
					_ => Colors.Removed
				};
				double details = Half > 420.0 ? SizeWidth + DateWidth : Half > 240.0 ? SizeWidth : 0.0;
				Text(g, i.RelativePath + (fileEntry.IsDirectory ? "/" : ""), new Rect(x + 10.0, r.Y, Half - details - 16.0, r.Height), nameBrush);
				if (details > 0.0 && !fileEntry.IsDirectory)
				{
					Text(g, Format.Size(fileEntry.Size), new Rect(x + Half - details, r.Y, 68.0, r.Height), Colors.Muted, right: true);
				}
				if (details > SizeWidth)
				{
					Text(g, Format.Date(fileEntry.ModifiedUtc), new Rect(x + Half - DateWidth + 6.0, r.Y, DateWidth, r.Height), Colors.Muted);
				}
			}
		}
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
		Point position = e.GetPosition(this);
		int index = RowAt(position);
		if (index < 0)
		{
			return;
		}
		bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		CompareRow row = Rows[index];
		if (!shift && !control && position.X > Half && position.X < Half + ActionWidth)
		{
			List<SyncAction> actions = new[] { SyncAction.None, SyncAction.CopyToRight, SyncAction.CopyToLeft }.Where((SyncAction a) => IsPossible(row.Item, a)).ToList();
			row.Action = actions[(actions.IndexOf(row.Action) + 1) % actions.Count];
			ActionsChanged?.Invoke();
		}
		else if (shift)
		{
			_selected.Clear();
			for (int i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index); i++)
			{
				_selected.Add(Rows[i]);
			}
		}
		else if (control)
		{
			if (!_selected.Remove(row))
			{
				_selected.Add(row);
			}
			_anchor = index;
		}
		else
		{
			_selected.Clear();
			_selected.Add(row);
			_anchor = index;
		}
		CursorRow = index;
		InvalidateVisual();
		if (e.ClickCount == 2 && (position.X <= Half || position.X >= Half + ActionWidth))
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
		bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		if (Moved(e.Key) is { } index)
		{
			_selected.Clear();
			if (!shift)
			{
				_anchor = index;
			}
			for (int i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index); i++)
			{
				_selected.Add(Rows[i]);
			}
			CursorRow = index;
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
