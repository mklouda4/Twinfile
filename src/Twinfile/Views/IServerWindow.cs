using Twinfile.Core.FileSystems;

namespace Twinfile.App.Views;

/// <summary>Okno, které dál čte ze složek, nad kterými bylo otevřené.</summary>
internal interface IServerWindow
{
	bool Uses(IFileSystem fs);
}
