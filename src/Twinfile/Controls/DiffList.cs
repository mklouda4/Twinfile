using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Twinfile.Core.Compare;

namespace Twinfile.App.Controls;

public sealed class DiffList : RowCanvas
{
	private const double NumberWidth = 52.0;

	public IReadOnlyList<DiffRow> Rows { get; private set; } = Array.Empty<DiffRow>();

	public override int Count => Rows.Count;

	public int DifferenceBlocks => Rows.Where((DiffRow r, int i) => r.Kind != DiffKind.Same && (i == 0 || Rows[i - 1].Kind == DiffKind.Same)).Count();

	public DiffList()
	{
		BaseRowHeight = 20.0;
	}

	public void SetRows(IReadOnlyList<DiffRow> rows)
	{
		Rows = rows;
		CursorRow = 0;
		Scroll = 0.0;
		Refresh();
	}

	public void Jump(int step)
	{
		for (int i = CursorRow + step; i >= 0 && i < Count; i += step)
		{
			if (Starts(i))
			{
				CursorRow = i;
				Scroll = (double)i * RowHeight - ViewHeight / 3.0;
				break;
			}
		}
		bool Starts(int num)
		{
			if (Rows[num].Kind != DiffKind.Same)
			{
				if (num != 0)
				{
					return Rows[num - 1].Kind == DiffKind.Same;
				}
				return true;
			}
			return false;
		}
	}

	protected override void DrawRow(DrawingContext g, int index, Rect r)
	{
		DiffRow diffRow = Rows[index];
		double half = r.Width / 2.0;
		bool flag = diffRow.Kind == DiffKind.Changed;
		int? leftNumber = diffRow.LeftNumber;
		string? left = diffRow.Left;
		IBrush? back;
		if (flag)
		{
			back = Colors.ChangedBack;
		}
		else
		{
			back = ((diffRow.Kind == DiffKind.LeftOnly) ? Colors.RemovedBack : null);
		}
		Side(0.0, leftNumber, left, back);
		double x = half;
		int? rightNumber = diffRow.RightNumber;
		string? right = diffRow.Right;
		IBrush? back2;
		if (flag)
		{
			back2 = Colors.ChangedBack;
		}
		else
		{
			back2 = ((diffRow.Kind == DiffKind.RightOnly) ? Colors.AddedBack : null);
		}
		Side(x, rightNumber, right, back2);
		g.DrawLine(new Pen(Colors.Line), new Point(half, r.Y), new Point(half, r.Bottom));
		if (index == CursorRow && diffRow.Kind != DiffKind.Same)
		{
			g.FillRectangle(Colors.Cursor, new Rect(0.0, r.Y, 3.0, r.Height));
		}
		void Side(double num, int? number, string? text, IBrush? brush)
		{
			Rect rect = new Rect(num, r.Y, half - 1.0, r.Height);
			if (brush != null && text != null)
			{
				g.FillRectangle(brush, rect);
			}
			else if (text == null)
			{
				g.FillRectangle(Colors.Alternate, rect);
			}
			Text(g, number?.ToString() ?? "", new Rect(num, r.Y, 42.0, r.Height), Colors.Muted, right: true, mono: true, bold: false, TextSize - 1.0);
			Text(g, (text ?? "").Replace("\t", "    "), new Rect(num + 52.0, r.Y, half - 52.0 - 4.0, r.Height), Colors.Ink, right: false, mono: true, bold: false, TextSize - 0.5);
		}
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		double? num = e.Key switch
		{
			Key.Down => (double?)(Scroll + RowHeight), 
			Key.Up => Scroll - RowHeight, 
			Key.PageDown => Scroll + ViewHeight, 
			Key.PageUp => Scroll - ViewHeight, 
			Key.Home => 0.0, 
			Key.End => double.MaxValue, 
			_ => null, 
		};
		if (num.HasValue)
		{
			double valueOrDefault = num.GetValueOrDefault();
			Scroll = valueOrDefault;
			e.Handled = true;
		}
	}
}
