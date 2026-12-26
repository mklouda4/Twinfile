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
		Func<string, string, bool> func = (ignoreWhitespace ? ((Func<string, string, bool>)((string x, string y) => string.Concat(x.Where((char c) => !char.IsWhiteSpace(c))) == string.Concat(y.Where((char c) => !char.IsWhiteSpace(c))))) : new Func<string, string, bool>(string.Equals));
		int num;
		for (num = 0; num < a.Length && num < b.Length && func(a[num], b[num]); num++)
		{
		}
		int num2 = a.Length;
		int num3 = b.Length;
		while (num2 > num && num3 > num && func(a[num2 - 1], b[num3 - 1]))
		{
			num2--;
			num3--;
		}
		List<DiffRow> rows = new List<DiffRow>();
		for (int num4 = 0; num4 < num; num4++)
		{
			Same(num4, num4);
		}
		int num5 = num;
		int num6 = num;
		foreach (var (num7, num8) in Matches(a, b, num, num2, num3, func).Append((num2, num3)))
		{
			while (num5 < num7 || num6 < num8)
			{
				bool flag = num5 < num7;
				bool flag2 = num6 < num8;
				rows.Add(new DiffRow((flag & flag2) ? DiffKind.Changed : (flag ? DiffKind.LeftOnly : DiffKind.RightOnly), flag ? new int?(num5 + 1) : ((int?)null), flag ? a[num5] : null, flag2 ? new int?(num6 + 1) : ((int?)null), flag2 ? b[num6] : null));
				if (flag)
				{
					num5++;
				}
				if (flag2)
				{
					num6++;
				}
			}
			if (num7 < num2 && num8 < num3)
			{
				Same(num7, num8);
				num5++;
				num6++;
			}
		}
		for (int num9 = 0; num9 < a.Length - num2; num9++)
		{
			Same(num2 + num9, num3 + num9);
		}
		return rows;
		void Same(int i, int j)
		{
			rows.Add(new DiffRow(DiffKind.Same, i + 1, a[i], j + 1, b[j]));
		}
	}

	private static List<(int, int)> Matches(string[] a, string[] b, int start, int endA, int endB, Func<string, string, bool> equal)
	{
		int num = endA - start;
		int num2 = endB - start;
		if (num == 0 || num2 == 0)
		{
			return new List<(int, int)>();
		}
		int num3 = Math.Min(num + num2, 4000);
		int[] array = new int[2 * num3 + 3];
		int num4 = num3 + 1;
		List<int[]> list = new List<int[]>();
		for (int i = 0; i <= num3; i++)
		{
			list.Add(array[(num4 - i - 1)..(num4 + i + 2)]);
			for (int j = -i; j <= i; j += 2)
			{
				int num5 = ((j == -i || (j != i && array[num4 + j - 1] < array[num4 + j + 1])) ? array[num4 + j + 1] : (array[num4 + j - 1] + 1));
				int num6 = num5 - j;
				while (num5 < num && num6 < num2 && equal(a[start + num5], b[start + num6]))
				{
					num5++;
					num6++;
				}
				array[num4 + j] = num5;
				if (num5 >= num && num6 >= num2)
				{
					return Backtrack(list, num, num2, start);
				}
			}
		}
		return new List<(int, int)>();
	}

	private static List<(int, int)> Backtrack(List<int[]> trace, int x, int y, int start)
	{
		List<(int, int)> list = new List<(int, int)>();
		for (int num = trace.Count - 1; num >= 0; num--)
		{
			int[] array = trace[num];
			int num2 = num + 1;
			int num3 = x - y;
			int num4 = ((num3 == -num || (num3 != num && array[num2 + num3 - 1] < array[num2 + num3 + 1])) ? (num3 + 1) : (num3 - 1));
			int num5 = ((num != 0) ? array[num2 + num4] : 0);
			int num6 = ((num != 0) ? (num5 - num4) : 0);
			while (x > num5 && y > num6)
			{
				x--;
				y--;
				list.Add((start + x, start + y));
			}
			x = num5;
			y = num6;
		}
		list.Reverse();
		return list;
	}
}
