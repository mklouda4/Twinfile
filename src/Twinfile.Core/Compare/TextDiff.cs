using System;
using System.Collections.Generic;
using System.Linq;

namespace Twinfile.Core.Compare;

public static class TextDiff
{
	private const int MaxEdits = 4000;

	public static string[] SplitLines(string text)
	{
		return text.ReplaceLineEndings("\n").Split('\n');
	}

	public static IReadOnlyList<DiffRow> Compare(string[] a, string[] b, bool ignoreWhitespace = false)
	{
		Func<string, string, bool> equal = ignoreWhitespace ? (x, y) => WithoutWhitespace(x) == WithoutWhitespace(y) : string.Equals;
		int start;
		for (start = 0; start < a.Length && start < b.Length && equal(a[start], b[start]); start++)
		{
		}
		int endA = a.Length;
		int endB = b.Length;
		while (endA > start && endB > start && equal(a[endA - 1], b[endB - 1]))
		{
			endA--;
			endB--;
		}
		List<DiffRow> rows = new List<DiffRow>();
		for (int k = 0; k < start; k++)
		{
			Same(k, k);
		}
		int i1 = start;
		int j1 = start;
		foreach (var (matchA, matchB) in Matches(a, b, start, endA, endB, equal).Append((endA, endB)))
		{
			while (i1 < matchA || j1 < matchB)
			{
				bool hasA = i1 < matchA;
				bool hasB = j1 < matchB;
				rows.Add(new DiffRow((hasA & hasB) ? DiffKind.Changed : (hasA ? DiffKind.LeftOnly : DiffKind.RightOnly), hasA ? i1 + 1 : null, hasA ? a[i1] : null, hasB ? j1 + 1 : null, hasB ? b[j1] : null));
				if (hasA)
				{
					i1++;
				}
				if (hasB)
				{
					j1++;
				}
			}
			if (matchA < endA && matchB < endB)
			{
				Same(matchA, matchB);
				i1++;
				j1++;
			}
		}
		for (int tail = 0; tail < a.Length - endA; tail++)
		{
			Same(endA + tail, endB + tail);
		}
		return rows;
		void Same(int i, int j)
		{
			rows.Add(new DiffRow(DiffKind.Same, i + 1, a[i], j + 1, b[j]));
		}
	}

	private static string WithoutWhitespace(string text)
	{
		return string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
	}

	/// <summary>Myersův algoritmus: nejkratší posloupnost úprav. Nad MaxEdits to vzdá a vrátí prázdno.</summary>
	private static List<(int, int)> Matches(string[] a, string[] b, int start, int endA, int endB, Func<string, string, bool> equal)
	{
		int lengthA = endA - start;
		int lengthB = endB - start;
		if (lengthA == 0 || lengthB == 0)
		{
			return new List<(int, int)>();
		}
		int limit = Math.Min(lengthA + lengthB, MaxEdits);
		int[] furthest = new int[2 * limit + 3];
		int middle = limit + 1;
		List<int[]> trace = new List<int[]>();
		for (int edits = 0; edits <= limit; edits++)
		{
			trace.Add(furthest[(middle - edits - 1)..(middle + edits + 2)]);
			for (int diagonal = -edits; diagonal <= edits; diagonal += 2)
			{
				int x = ((diagonal == -edits || (diagonal != edits && furthest[middle + diagonal - 1] < furthest[middle + diagonal + 1])) ? furthest[middle + diagonal + 1] : (furthest[middle + diagonal - 1] + 1));
				int y = x - diagonal;
				while (x < lengthA && y < lengthB && equal(a[start + x], b[start + y]))
				{
					x++;
					y++;
				}
				furthest[middle + diagonal] = x;
				if (x >= lengthA && y >= lengthB)
				{
					return Backtrack(trace, lengthA, lengthB, start);
				}
			}
		}
		return new List<(int, int)>();
	}

	private static List<(int, int)> Backtrack(List<int[]> trace, int x, int y, int start)
	{
		List<(int, int)> matches = new List<(int, int)>();
		for (int edits = trace.Count - 1; edits >= 0; edits--)
		{
			int[] furthest = trace[edits];
			int middle = edits + 1;
			int diagonal = x - y;
			int previous = ((diagonal == -edits || (diagonal != edits && furthest[middle + diagonal - 1] < furthest[middle + diagonal + 1])) ? (diagonal + 1) : (diagonal - 1));
			int previousX = ((edits != 0) ? furthest[middle + previous] : 0);
			int previousY = ((edits != 0) ? (previousX - previous) : 0);
			while (x > previousX && y > previousY)
			{
				x--;
				y--;
				matches.Add((start + x, start + y));
			}
			x = previousX;
			y = previousY;
		}
		matches.Reverse();
		return matches;
	}
}
