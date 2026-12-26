using Twinfile.Core.Git;

namespace Twinfile.Core.Tests;

public sealed class GitGraphTests
{
	/// <summary>Zápis „potomek:rodič,rodič“ od nejnovějšího.</summary>
	private static IReadOnlyList<GitGraphRow> Layout(params string[] commits) => GitGraph.Layout(commits.Select(c =>
	{
		string[] parts = c.Split(':');
		return new GitCommit(parts[0], parts[0], parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries), [], "", default, "");
	}).ToList());

	private static string Lines(GitGraphRow row, bool upper) =>
		string.Join(" ", row.Lines.Where(l => l.Upper == upper).Select(l => $"{l.From}-{l.To}").Order());

	[Fact]
	public void Straight_history_stays_in_one_column()
	{
		IReadOnlyList<GitGraphRow> rows = Layout("c:b", "b:a", "a:");
		Assert.All(rows, r => Assert.Equal((0, 0), (r.Column, r.Color)));
		Assert.Equal(["", "0-0", "0-0"], rows.Select(r => Lines(r, upper: true)));
		Assert.Equal(["0-0", "0-0", ""], rows.Select(r => Lines(r, upper: false)));
	}

	[Fact]
	public void Merged_branch_gets_its_own_column_and_returns()
	{
		IReadOnlyList<GitGraphRow> rows = Layout("m:b,x", "x:a", "b:a", "a:");
		Assert.Equal([0, 1, 0, 0], rows.Select(r => r.Column));
		Assert.Equal("0-0 0-1", Lines(rows[0], upper: false));
		Assert.Equal("0-0 1-1", Lines(rows[1], upper: false));
		Assert.Equal("0-0 1-1", Lines(rows[2], upper: false));
		Assert.Equal("0-0 1-0", Lines(rows[3], upper: true));
		Assert.NotEqual(rows[0].Color, rows[1].Color);
	}

	[Fact]
	public void Freed_column_is_reused()
	{
		IReadOnlyList<GitGraphRow> rows = Layout("d:", "c:", "b:a", "a:");
		Assert.All(rows, r => Assert.Equal(0, r.Column));
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public void Lines_always_continue_in_the_next_row(int seed)
	{
		Random random = new(seed);
		string[] commits = Enumerable.Range(0, 400).Select(i => $"{i}:" + string.Join(",",
			Enumerable.Range(0, random.Next(1, 4)).Select(_ => i + random.Next(1, 12)).Where(p => p < 400).Distinct())).ToArray();
		IReadOnlyList<GitGraphRow> rows = Layout(commits);
		for (int i = 1; i < rows.Count; i++)
		{
			Assert.Equal(
				rows[i - 1].Lines.Where(l => !l.Upper).Select(l => l.To).Distinct().Order(),
				rows[i].Lines.Where(l => l.Upper).Select(l => l.From).Distinct().Order());
		}
	}
}
