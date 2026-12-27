using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Twinfile.App.Services;

/// <summary>
/// Nastaví Twinfile jako výchozí program pro složky, disky a Win+E. Zapisuje jen do registru
/// přihlášeného uživatele a původní hodnoty si odkládá, aby je uměl vrátit.
/// </summary>
public sealed class ExplorerReplacement(IRegistryValues registry, string executable, Func<string, bool>? exists = null)
{
	private const string Classes = @"Software\Classes\";

	private const string WinE = Classes + @"CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command";

	private const string Backup = @"Software\Twinfile\PreviousFileManager";

	private const string Verb = "twinfile";

	private static readonly string[] Targets = ["Directory", "Drive"];

	private readonly Func<string, bool> _exists = exists ?? File.Exists;

	/// <summary>Null mimo Windows a při spuštění přes „dotnet Twinfile.dll“, kdy není co zaregistrovat.</summary>
	public static ExplorerReplacement? ForCurrentApp()
	{
		string? path = Environment.ProcessPath;
		return OperatingSystem.IsWindows() && path != null && !Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
			? new ExplorerReplacement(new CurrentUserRegistry(), path)
			: null;
	}

	public bool IsEnabled => registry.Read(Shell("Directory"), "") == Verb;

	/// <summary>Zapsaný příkaz spouští tuhle kopii Twinfile, ne třeba přenosnou v jiné složce.</summary>
	public bool PointsHere => Targets.Any(target => executable.Equals(RegisteredProgram(target), StringComparison.OrdinalIgnoreCase));

	public void Enable()
	{
		foreach (string target in Targets)
		{
			string shell = Shell(target);
			string? previous = registry.Read(shell, "");
			if (previous != Verb)
			{
				Keep(target, previous);
			}
			string verb = shell + "\\" + Verb;
			registry.Write(verb, "", "Twinfile");
			registry.Write(verb, "Icon", $"\"{executable}\",0");
			registry.Write(verb + @"\command", "", $"\"{executable}\" \"%1\"");
			// Až nakonec: dokud není příkaz celý, nesmí být výchozí.
			registry.Write(shell, "", Verb);
		}
		string? command = registry.Read(WinE, "");
		if (!IsOurs(command))
		{
			Keep("WinE", command);
			Keep("WinEDelegate", registry.Read(WinE, "DelegateExecute"));
		}
		registry.Write(Backup, "Command", WinECommand);
		registry.Write(WinE, "", WinECommand);
		registry.Write(WinE, "DelegateExecute", "");
	}

	public void Disable()
	{
		foreach (string target in Targets)
		{
			string shell = Shell(target);
			// Když mezitím výchozí program převzal někdo jiný, nesahá se mu na to.
			if (registry.Read(shell, "") == Verb)
			{
				Restore(shell, "", target);
			}
			registry.RemoveKey(shell + "\\" + Verb);
		}
		if (IsOurs(registry.Read(WinE, "")))
		{
			if (registry.Read(Backup, "WinE") == null)
			{
				registry.RemoveKey(WinE);
			}
			else
			{
				Restore(WinE, "", "WinE");
				Restore(WinE, "DelegateExecute", "WinEDelegate");
			}
		}
		registry.RemoveKey(Backup);
	}

	/// <summary>Po přesunu portable složky opraví cestu, jakmile se Twinfile spustí z nového místa.</summary>
	public bool Repair()
	{
		string? program = IsEnabled ? RegisteredProgram("Directory") : null;
		if (program == null || program.Equals(executable, StringComparison.OrdinalIgnoreCase) || _exists(program))
		{
			return false;
		}
		Enable();
		return true;
	}

	public static void NotifyShell()
	{
		if (OperatingSystem.IsWindows())
		{
			SHChangeNotify(0x08000000, 0, 0, 0);
		}
	}

	private string? RegisteredProgram(string target)
	{
		return registry.Read(Shell(target) + "\\" + Verb + @"\command", "")?.Split('"') is { Length: > 2 } parts ? parts[1] : null;
	}

	private string WinECommand => $"\"{executable}\"";

	private static string Shell(string target)
	{
		return Classes + target + @"\shell";
	}

	private bool IsOurs(string? command)
	{
		return command != null && command == registry.Read(Backup, "Command");
	}

	private void Keep(string name, string? value)
	{
		if (value == null)
		{
			registry.Remove(Backup, name);
		}
		else
		{
			registry.Write(Backup, name, value);
		}
	}

	private void Restore(string key, string name, string backup)
	{
		string? value = registry.Read(Backup, backup);
		if (value == null)
		{
			registry.Remove(key, name);
		}
		else
		{
			registry.Write(key, name, value);
		}
	}

	[DllImport("shell32.dll")]
	private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
