using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Twinfile.Core.Operations;
using Twinfile.Core.Storage;

namespace Twinfile.App.Services;

public sealed class Settings
{
	public LayoutMode Layout { get; set; }

	public string Theme { get; set; } = "Default";

	public double FontSize { get; set; } = 13.0;

	public Dictionary<string, string> Shortcuts { get; set; } = new Dictionary<string, string>();

	public bool CompareByContent { get; set; } = true;

	public bool CompareIgnoreTime { get; set; } = true;

	public bool CompareRecursive { get; set; } = true;

	public bool ShowHidden { get; set; }

	/// <summary>Počítat velikosti složek samo. Řídí se tím i web.</summary>
	public bool FolderSizes { get; set; } = true;

	/// <summary>Jednou denně se zeptat GitHubu na novou verzi.</summary>
	public bool CheckUpdates { get; set; } = true;

	/// <summary>Novou verzi i sám nainstalovat, po čase <see cref="AutoUpdateTime"/>. Jen nainstalovaný Twinfile.</summary>
	public bool AutoUpdate { get; set; }

	public TimeOnly AutoUpdateTime { get; set; } = new TimeOnly(3, 0);

	public List<string> LeftTabs { get; set; } = new List<string>();

	public List<string> RightTabs { get; set; } = new List<string>();

	public List<ConnectionProfile> Connections { get; set; } = new List<ConnectionProfile>();

	public string Language { get; set; } = "";

	public bool CommanderSidebar { get; set; }

	public bool ExplorerSidebar { get; set; } = true;

	public double SidebarWidth { get; set; } = 230.0;

	public bool ShowQuickAccess { get; set; } = true;

	public bool ShowComputer { get; set; } = true;

	public bool ShowServers { get; set; } = true;

	public List<string> Pinned { get; set; } = new List<string>();

	public List<SidebarSection> Sections { get; set; } = new List<SidebarSection>();

	public string TerminalScheme { get; set; } = "Theme";

	public string TerminalBack { get; set; } = "#101418";

	public string TerminalInk { get; set; } = "#E6E6E6";

	public double TerminalHeight { get; set; } = 280.0;

	public bool ShowCommandLine { get; set; } = true;

	public ShellKind Shell { get; set; } = Twinfile.Core.Operations.Shell.Available[0];

	public TypingMode Typing { get; set; }

	public bool ConfirmCopy { get; set; } = true;

	public bool ConfirmRecycle { get; set; } = true;

	public string? Viewer { get; set; }

	public string? Editor { get; set; }

	public List<EditorRule> EditorRules { get; set; } = new List<EditorRule>();

	public string? EditorFor(string fileName)
	{
		string extension = Path.GetExtension(fileName).TrimStart('.');
		string? text = EditorRules.FirstOrDefault((EditorRule r) => r.Extensions.Split(new char[3] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Any((string e) => e.TrimStart('*').TrimStart('.').Equals(extension, StringComparison.OrdinalIgnoreCase)))?.Program ?? Editor;
		if (!string.IsNullOrWhiteSpace(text))
		{
			return text;
		}
		return null;
	}
}
