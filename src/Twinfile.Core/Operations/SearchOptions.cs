namespace Twinfile.Core.Operations;

public sealed record SearchOptions
{
	public string Names { get; init; } = "";

	public string Text { get; init; } = "";

	public bool MatchCase { get; init; }

	public bool Recursive { get; init; } = true;

	public bool IncludeHidden { get; init; }
}
