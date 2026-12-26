using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

internal static class Copying
{
	/// <summary>Spustí kopírování. Bez zadané odpovědi test spadne, jakmile se jádro zeptá na konflikt.</summary>
	public static async Task<OperationResult> Run(IReadOnlyList<CopyItem> items, bool move, ConflictChoice? answer = null, CancellationToken ct = default)
	{
		// Výjimku z odpovědi by jádro zapsalo mezi chyby souborů, proto se kontroluje až po doběhnutí.
		string? unexpected = null;
		OperationResult result = await new CopyEngine((_, target, _) =>
		{
			unexpected ??= answer == null ? target.Path : null;
			return Task.FromResult(new ConflictDecision(answer ?? ConflictChoice.Skip));
		}).RunAsync(items, move, null, ct);
		Assert.True(unexpected == null, "Nečekaný konflikt: " + unexpected);
		return result;
	}

	public static async Task<IReadOnlyList<CopyItem>> Items(Location from, Location to, params string[] names)
	{
		List<FileEntry> entries = [];
		foreach (string name in names)
		{
			entries.Add(await from.FileSystem.FindAsync(from.Child(name).Path) ?? throw new FileNotFoundException(name));
		}
		return CopyEngine.Items(from, entries, to);
	}
}
