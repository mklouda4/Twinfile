using System.Collections.Generic;

namespace Twinfile.Core.Storage;

public sealed class SidebarSection
{
	public string Name { get; set; } = "";

	public List<string> Folders { get; set; } = new List<string>();
}
