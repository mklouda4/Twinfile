using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Twinfile.App.Services;
using Twinfile.Core.Git;

namespace Twinfile.App.Controls;

/// <summary>Historie s grafem větví.</summary>
public sealed class GitHistoryList : RowCanvas
{
	/// <summary>Víc souběžných větví by nenechalo místo na popis.</summary>
	private const int MaxColumns = 14;

	private static readonly string[] Light = { "#0B6E75", "#B3541E", "#6A4FB3", "#2F7D32", "#B0246B", "#1F62B5", "#8A6A00" };

	private static readonly string[] Dark = { "#4FC3CC", "#F0955C", "#B09CF0", "#7BD296", "#F07DB4", "#7DB2F5", "#E0C050" };

	private IBrush[] _colors = Array.Empty<IBrush>();

	private int _columns = 1;

	private IReadOnlyList<GitGraphRow> _rows = Array.Empty<GitGraphRow>();

	/// <summary>Kurzor přešel na jiný commit.</summary>
	public event Action<GitCommit>? Selected;

	public IReadOnlyList<GitGraphRow> Rows
	{
		get => _rows;
		set
		{
			_rows = value;
			_columns = Math.Clamp(value.SelectMany(r => r.Lines).Select(l => Math.Max(l.From, l.To) + 1).DefaultIfEmpty(1).Max(), 1, MaxColumns);
			CursorRow = 0;
			Scroll = 0.0;
			Select(0);
		}
	}

	public override int Count => _rows.Count;

	private double Step => TextSize * 1.15;

	protected override void OnLookChanged()
	{
		_colors = (ColorTheme.Current.IsDark ? Dark : Light).Select(c => (IBrush)new SolidColorBrush(Color.Parse(c)).ToImmutable()).ToArray();
		base.OnLookChanged();
	}

	protected override void DrawRow(DrawingContext g, int index, Rect r)
	{
		GitGraphRow row = _rows[index];
		if (index == CursorRow)
		{
			g.FillRectangle(Colors.Selection, r);
			if (IsFocused)
			{
				g.DrawRectangle(new Pen(Colors.Cursor, 1.5), r.Deflate(1.0), 3f);
			}
		}

		double graphWidth = 12.0 + _columns * Step;
		using (g.PushClip(new Rect(r.X, r.Y, graphWidth, r.Height)))
		{
			DrawGraph(g, row, r);
		}

		double scale = TextSize / 13.0;
		double dateWidth = 126.0 * scale;
		double authorWidth = Math.Min(150.0 * scale, r.Width * 0.18);
		double idWidth = 74.0 * scale;
		double right = r.Width - dateWidth - authorWidth - idWidth;
		double x = graphWidth + 4.0;
		foreach (string name in row.Commit.Refs)
		{
			double width = Math.Min(Measure(name) + 12.0, right - x - 60.0);
			if (width < 24.0)
			{
				break;
			}
			Rect chip = new Rect(x, r.Y + 3.0, width, r.Height - 6.0);
			g.DrawRectangle(Colors.Back, new Pen(ColorOf(row.Color), 1.2), chip, 4.0, 4.0);
			Text(g, name, new Rect(chip.X + 6.0, r.Y, chip.Width - 10.0, r.Height), Colors.Ink, size: TextSize - 1.0);
			x += width + 6.0;
		}
		Text(g, row.Commit.Subject, new Rect(x, r.Y, Math.Max(0.0, right - x - 10.0), r.Height), Colors.Ink);
		Text(g, row.Commit.Author, new Rect(right, r.Y, authorWidth - 10.0, r.Height), Colors.Muted);
		Text(g, Format.Date(row.Commit.TimeUtc), new Rect(right + authorWidth, r.Y, dateWidth - 8.0, r.Height), Colors.Muted);
		Text(g, row.Commit.ShortId, new Rect(right + authorWidth + dateWidth, r.Y, idWidth - 6.0, r.Height), Colors.Muted, mono: true);
	}

	private void DrawGraph(DrawingContext g, GitGraphRow row, Rect r)
	{
		double middle = r.Y + r.Height / 2.0;
		foreach (GitGraphLine line in row.Lines)
		{
			Pen pen = new Pen(ColorOf(line.Color), 2.0);
			Point from = new Point(X(line.From), line.Upper ? r.Y : middle);
			Point to = new Point(X(line.To), line.Upper ? middle : r.Bottom);
			if (line.From == line.To)
			{
				g.DrawLine(pen, from, to);
				continue;
			}
			double half = (from.Y + to.Y) / 2.0;
			StreamGeometry curve = new StreamGeometry();
			using (StreamGeometryContext path = curve.Open())
			{
				path.BeginFigure(from, isFilled: false);
				path.CubicBezierTo(new Point(from.X, half), new Point(to.X, half), to);
				path.EndFigure(isClosed: false);
			}
			g.DrawGeometry(null, pen, curve);
		}
		Point center = new Point(X(row.Column), middle);
		bool merge = row.Commit.Parents.Count > 1;
		g.DrawEllipse(merge ? Colors.Back : ColorOf(row.Color), new Pen(ColorOf(row.Color), 2.0), center, 3.6, 3.6);
	}

	private double X(int column) => 12.0 + column * Step;

	private IBrush ColorOf(int color) => _colors[color % _colors.Length];

	private double Measure(string text)
	{
		return new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), TextSize - 1.0, null).Width;
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		Focus();
		int row = RowAt(e.GetPosition(this));
		if (row >= 0)
		{
			Select(row);
			ShowCursor();
		}
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (!e.Handled && Count > 0 && Moved(e.Key) is { } row)
		{
			Select(row);
			ShowCursor();
			e.Handled = true;
		}
	}

	private void Select(int row)
	{
		CursorRow = row;
		if (row < Count)
		{
			Selected?.Invoke(_rows[row].Commit);
		}
	}
}
