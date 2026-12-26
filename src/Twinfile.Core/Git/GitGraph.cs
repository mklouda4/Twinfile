using System.Collections.Generic;
using System.Linq;

namespace Twinfile.Core.Git;

/// <summary>Čára v jednom řádku grafu. Horní polovina vede od horního okraje ke středu, dolní od středu dolů.</summary>
/// <param name="Color">Pořadí barvy; čára si ji drží po celé délce.</param>
public readonly record struct GitGraphLine(int From, int To, bool Upper, int Color);

/// <param name="Column">Sloupec, ve kterém leží tečka commitu.</param>
public sealed record GitGraphRow(GitCommit Commit, int Column, int Color, IReadOnlyList<GitGraphLine> Lines);

/// <summary>Rozmístí commity do sloupců. Rodič musí být v seznamu vždy až za potomkem (git log --topo-order).</summary>
public static class GitGraph
{
	/// <summary>Sloupec čekající na commit, ke kterému jeho čára vede.</summary>
	private sealed record Lane(string Waiting, int Color);

	public static IReadOnlyList<GitGraphRow> Layout(IReadOnlyList<GitCommit> commits)
	{
		List<GitGraphRow> rows = new List<GitGraphRow>(commits.Count);
		List<Lane?> lanes = new List<Lane?>();
		int colors = 0;
		foreach (GitCommit commit in commits)
		{
			List<GitGraphLine> lines = new List<GitGraphLine>();
			int column = lanes.FindIndex(l => l?.Waiting == commit.Id);
			int color = column >= 0 ? lanes[column]!.Color : colors++;
			if (column < 0)
			{
				column = Free(lanes);
			}
			for (int i = 0; i < lanes.Count; i++)
			{
				if (lanes[i] is not { } lane)
				{
					continue;
				}
				if (lane.Waiting == commit.Id)
				{
					lines.Add(new GitGraphLine(i, column, true, lane.Color));
					lanes[i] = null;
				}
				else
				{
					lines.Add(new GitGraphLine(i, i, true, lane.Color));
					lines.Add(new GitGraphLine(i, i, false, lane.Color));
				}
			}
			for (int i = 0; i < commit.Parents.Count; i++)
			{
				string parent = commit.Parents[i];
				int target = lanes.FindIndex(l => l?.Waiting == parent);
				// Hlavní větev nemá uhýbat doprava: obě čáry pak doběhnou až k rodiči.
				if (target < 0 || (i == 0 && target > column))
				{
					// První rodič pokračuje rovně, další (sloučené větve) dostanou vlastní sloupec.
					target = i == 0 ? column : Free(lanes, column);
					lanes[target] = new Lane(parent, i == 0 ? color : colors++);
				}
				lines.Add(new GitGraphLine(column, target, false, i == 0 ? color : lanes[target]!.Color));
			}
			while (lanes.Count > 0 && lanes[^1] == null)
			{
				lanes.RemoveAt(lanes.Count - 1);
			}
			rows.Add(new GitGraphRow(commit, column, color, lines));
		}
		return rows;
	}

	private static int Free(List<Lane?> lanes, int except = -1)
	{
		for (int i = 0; i < lanes.Count; i++)
		{
			if (lanes[i] == null && i != except)
			{
				return i;
			}
		}
		lanes.Add(null);
		return lanes.Count - 1 == except ? Free(lanes, except) : lanes.Count - 1;
	}
}
