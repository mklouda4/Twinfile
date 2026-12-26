using Twinfile.Core.Compare;

namespace Twinfile.App.Controls;

public sealed class CompareRow(CompareItem item)
{
	public CompareItem Item => item;

	public SyncAction Action { get; set; } = item.SuggestedAction;
}
