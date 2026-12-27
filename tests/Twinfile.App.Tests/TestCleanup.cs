// Jazyk je společný pro celý proces a mění ho i založení AppState, souběžné testy by si ho přepínaly pod rukama.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Twinfile.App.Tests;

internal static class TestCleanup
{
	/// <summary>Smaže složku testu. Zjišťování stavu Gitu na pozadí ji může po zavření záložky ještě chvilku držet.</summary>
	public static void Delete(string folder)
	{
		for (int i = 0; ; i++)
		{
			try
			{
				Directory.Delete(folder, recursive: true);
				return;
			}
			catch (IOException) when (i < 100)
			{
				Thread.Sleep(50);
			}
		}
	}
}
