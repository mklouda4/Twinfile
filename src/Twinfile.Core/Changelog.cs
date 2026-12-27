using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Twinfile.Core;

public sealed record Release(string Version, DateOnly Date, IReadOnlyList<Change> Changes);

public sealed record Change(string Title, IReadOnlyList<string> Details);

/// <summary>Co je v které verzi nového. Při vydání to z commitů sestaví version.ps1, bez něj je seznam prázdný.</summary>
public static class Changelog
{
	public static IReadOnlyList<Release> Load()
	{
		using Stream? json = typeof(Changelog).Assembly.GetManifestResourceStream("Twinfile.changelog.json");
		return json == null ? [] : Read(json);
	}

	public static IReadOnlyList<Release> Read(Stream json)
	{
		return JsonSerializer.Deserialize<List<Release>>(json, JsonSerializerOptions.Web)!;
	}
}
