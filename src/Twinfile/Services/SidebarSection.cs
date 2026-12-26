using System.Collections.Generic;

namespace Twinfile.App.Services;

public sealed class SidebarSection
{
	public string Name { get; set; } = "";

	public List<string> Folders { get; set; } = new List<string>();
}
