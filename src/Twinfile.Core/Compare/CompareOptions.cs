using System;
using System.Collections.Generic;

namespace Twinfile.Core.Compare;

public sealed record CompareOptions
{
	public bool Recursive { get; init; } = true;

	public bool ByContent { get; init; }

	public bool IgnoreTime { get; init; }

	public bool IncludeHidden { get; init; } = true;

	public IReadOnlySet<string>? Only { get; init; }

	public TimeSpan TimeTolerance { get; init; } = TimeSpan.FromSeconds(2L);
}
