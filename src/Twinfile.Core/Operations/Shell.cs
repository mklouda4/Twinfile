using System;
using Twinfile.Core.Localization;
using System.Linq;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.RegularExpressions.Generated;
using System.Threading;
using System.Threading.Tasks;

namespace Twinfile.Core.Operations;

public static partial class Shell
{
	private const string CommandVariable = "TWINFILE_COMMAND";

	private const string DirectoryVariable = "TWINFILE_DIRECTORY";

	private const string ScriptVariable = "TWINFILE_SCRIPT";

	private const string FilesVariable = "TWINFILE_FILES";

	/// <summary>Cmd zvládne řádek do 8191 znaků. Delší proměnnou mlčky vynechá, takže by skript běžel bez souborů.</summary>
	private const int MaxCmdScript = 8000;

	/// <summary>Windows spustí program s nejvýš 32767 znaky i s cestou k němu a přepínači.</summary>
	private const int MaxPowerShellScript = 32000;

	public static IReadOnlyList<ShellKind> Available
	{
		get
		{
			if (!OperatingSystem.IsWindows())
			{
				return new ShellKind[2]
				{
					ShellKind.Bash,
					ShellKind.Pwsh
				};
			}
			return new ShellKind[3]
			{
				ShellKind.Cmd,
				ShellKind.PowerShell,
				ShellKind.Pwsh
			};
		}
	}

	public static string Name(ShellKind kind)
	{
		return kind switch
		{
			ShellKind.Cmd => "cmd", 
			ShellKind.PowerShell => "Windows PowerShell", 
			ShellKind.Pwsh => "PowerShell 7 (pwsh)", 
			_ => "bash", 
		};
	}

	/// <summary>Na Windows vždy celá cesta, jinak by se mohl spustit stejně pojmenovaný program z otevřené složky.</summary>
	private static string Program(ShellKind kind)
	{
		if (!OperatingSystem.IsWindows())
		{
			return kind == ShellKind.Pwsh ? "pwsh" : "bash";
		}
		return kind switch
		{
			ShellKind.Cmd => InSystem("cmd.exe"), 
			ShellKind.PowerShell => InSystem("WindowsPowerShell\\v1.0\\powershell.exe"), 
			ShellKind.Pwsh => FindPwsh(), 
			_ => "bash", 
		};
	}

	private static string InSystem(string name)
	{
		return Path.Combine(Environment.SystemDirectory, name);
	}

	private static string FindPwsh()
	{
		string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
		return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Select((string folder) => folder.Trim('"'))
			.Where(Path.IsPathFullyQualified)
			.Select((string folder) => Path.Combine(folder, "pwsh.exe"))
			.FirstOrDefault(File.Exists, installed);
	}

	/// <summary>PowerShell bere jako apostrof i typografické uvozovky, zdvojit se musí všechny.</summary>
	private static string QuotePowerShell(string text)
	{
		return "'" + PowerShellQuotes().Replace(text, "$0$0") + "'";
	}

	[GeneratedRegex("['\\u2018\\u2019\\u201A\\u201B]")]
	private static partial Regex PowerShellQuotes();

	private static bool IsUnc(string path)
	{
		return path.StartsWith("\\\\", StringComparison.Ordinal);
	}

	public static ProcessStartInfo Build(ShellKind kind, string command, string directory)
	{
		ProcessStartInfo program = new ProcessStartInfo(Program(kind))
		{
			WorkingDirectory = directory,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8
		};
		switch (kind)
		{
		case ShellKind.Cmd:
			// Kódování si cmd přečte jen při startu, proto příkaz spouští až druhý cmd. Dostane ho z proměnné s opožděným
			// dosazením, takže ho ten první nečte a uvozovky, & ani % v něm nic nerozbijí. Stejně dostane síťovou složku.
			program.Environment[CommandVariable] = command;
			program.Arguments = "/d /v:on /s /c \"" + InSystem("chcp.com") + " 65001>nul & " + (IsUnc(directory) ? "pushd \"!" + DirectoryVariable + "!\" && " : "") + InSystem("cmd.exe") + " /d /s /c \"!" + CommandVariable + "!\"\"";
			if (IsUnc(directory))
			{
				program.Environment[DirectoryVariable] = directory;
				program.WorkingDirectory = Path.GetTempPath();
			}
			break;
		case ShellKind.Bash:
			program.ArgumentList.Add("-c");
			program.ArgumentList.Add(command);
			break;
		default:
		{
			string[] options = new string[3] { "-NoLogo", "-NonInteractive", "-Command" };
			foreach (string option in options)
			{
				program.ArgumentList.Add(option);
			}
			program.ArgumentList.Add("[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; " + command);
			break;
		}
		}
		return program;
	}

	/// <summary>Spustí skript ze souboru. Názvy souborů dostane jako parametry a žádný z nich se nepřečte jako příkaz.</summary>
	public static ProcessStartInfo BuildScript(ShellKind kind, string script, IReadOnlyList<string> files, string directory)
	{
		switch (kind)
		{
		case ShellKind.Cmd:
		{
			// Hodnotu proměnné už cmd znovu nerozvine, takže procenta v názvech zůstanou. Uvozovky v názvu na Windows být nemůžou.
			ProcessStartInfo program = Build(kind, "%" + ScriptVariable + "% %" + FilesVariable + "%", directory);
			program.Environment[ScriptVariable] = "\"" + script + "\"";
			// Prázdnou proměnnou by cmd nechal i s procenty.
			string names = files.Count == 0 ? " " : string.Join(' ', files.Select((string file) => "\"" + file + "\""));
			if (script.Length + names.Length > MaxCmdScript)
			{
				throw new IOException(L.T("Tolik souborů nejde skriptu v cmd předat najednou. Označ jich méně, nebo použij skript v PowerShellu."));
			}
			program.Environment[FilesVariable] = names;
			return program;
		}
		case ShellKind.Bash:
		{
			ProcessStartInfo program = Build(kind, "", directory);
			program.ArgumentList.Clear();
			foreach (string argument in files.Prepend(script))
			{
				program.ArgumentList.Add(argument);
			}
			return program;
		}
		default:
		{
			string command = string.Join(' ', files.Prepend(script).Select(QuotePowerShell));
			if (OperatingSystem.IsWindows() && command.Length > MaxPowerShellScript)
			{
				throw new IOException(L.T("Tolik souborů nejde skriptu předat najednou. Označ jich méně."));
			}
			ProcessStartInfo program = Build(kind, "& " + command + "; exit $LASTEXITCODE", directory);
			// Windows skripty ze souboru ve výchozím stavu nepustí. Tyhle si uživatel napsal sám.
			program.ArgumentList.Insert(0, "-ExecutionPolicy");
			program.ArgumentList.Insert(1, "Bypass");
			return program;
		}
		}
	}

	/// <summary>Text mezi procenty cmd nahradí proměnnou i v uvozovkách a zakázat mu to nejde.</summary>
	private static void CheckPercent(string directory)
	{
		if (directory.Contains('%'))
		{
			throw new IOException(L.T("Síťovou složku s procentem v názvu nejde v cmd otevřít. Zkus PowerShell."));
		}
	}

	private static string Enter(string directory)
	{
		if (!IsUnc(directory))
		{
			return "";
		}
		CheckPercent(directory);
		return "pushd \"" + directory + "\" & ";
	}

	public static ProcessStartInfo BuildWindow(ShellKind kind, string? command, string directory)
	{
		if (!OperatingSystem.IsWindows())
		{
			ProcessStartInfo linux = new ProcessStartInfo("x-terminal-emulator")
			{
				WorkingDirectory = directory
			};
			if (command != null)
			{
				foreach (string argument in new[] { "-e", "bash", "-c", command + "; exec bash" })
				{
					linux.ArgumentList.Add(argument);
				}
			}
			return linux;
		}
		ProcessStartInfo program = new ProcessStartInfo(Program(kind))
		{
			WorkingDirectory = directory,
			UseShellExecute = true
		};
		if (kind == ShellKind.Cmd)
		{
			if (IsUnc(directory))
			{
				program.WorkingDirectory = Path.GetTempPath();
			}
			string start = (Enter(directory) + command).TrimEnd(' ', '&');
			if (start != "")
			{
				program.Arguments = "/s /k \"" + start + "\"";
			}
		}
		else if (command != null)
		{
			foreach (string argument in new[] { "-NoExit", "-Command", command })
			{
				program.ArgumentList.Add(argument);
			}
		}
		return program;
	}

	public static (string Program, string[] Arguments, string Directory) Interactive(ShellKind kind, string directory)
	{
		switch (kind)
		{
		case ShellKind.Cmd:
			if (IsUnc(directory))
			{
				CheckPercent(directory);
				return (Program: Program(kind), Arguments: new string[3] { "/k", "pushd", directory }, Directory: Path.GetTempPath());
			}
			break;
		case ShellKind.PowerShell:
		case ShellKind.Pwsh:
			return (Program: Program(kind), Arguments: new string[1] { "-NoLogo" }, Directory: directory);
		}
		return (Program: Program(kind), Arguments: Array.Empty<string>(), Directory: directory);
	}

	/// <summary>
	/// Příkaz k napsání do terminálu. Řídicí znaky v názvu (Ctrl+C, Enter) by terminál provedl bez ohledu na uvozovky,
	/// takže by složka s podvrženým názvem mohla spustit cizí příkaz.
	/// </summary>
	public static string ChangeDirectoryCommand(ShellKind kind, string directory)
	{
		if (directory.Any(char.IsControl))
		{
			throw new IOException(L.T("Název složky obsahuje řídicí znaky, v terminálu ji proto nejde otevřít."));
		}
		if (kind == ShellKind.Cmd && IsUnc(directory))
		{
			CheckPercent(directory);
		}
		return kind switch
		{
			ShellKind.Cmd => (IsUnc(directory) ? "pushd " : "cd /d ") + "\"" + directory + "\"", 
			ShellKind.Bash => "cd -- '" + directory.Replace("'", "'\\''") + "'", 
			_ => "Set-Location -LiteralPath " + QuotePowerShell(directory), 
		};
	}

	/// <summary>
	/// Jde cestu napsat do terminálu na serveru? Jaký shell tam běží, nevíme, a každý čte uvozovky jinak
	/// (fish zpětné lomítko, csh vykřičník, cmd je nezná vůbec), proto jen znaky, které nikde nic neznamenají.
	/// </summary>
	public static bool IsSafeOnServer(string directory)
	{
		return directory.All((char c) => char.IsLetterOrDigit(c) || "/ ._-+@,=:".Contains(c));
	}

	public static ShellKind? AsShell(string command)
	{
		switch (command.Trim().ToLowerInvariant())
		{
		case "cmd":
		case "cmd.exe":
			return ShellKind.Cmd;
		case "powershell":
		case "powershell.exe":
			return ShellKind.PowerShell;
		case "pwsh":
		case "pwsh.exe":
			return ShellKind.Pwsh;
		case "bash":
			return ShellKind.Bash;
		default:
			return null;
		}
	}

	public static string? ChangeDirectoryTarget(string command, string current)
	{
		command = command.Trim();
		string target;
		if (OperatingSystem.IsWindows() && Drive().IsMatch(command))
		{
			target = command + "\\";
		}
		else
		{
			Match match = Cd().Match(command);
			if (!match.Success)
			{
				return null;
			}
			target = match.Groups[1].Value.Trim();
			if (target is ['"', .., '"'] or ['\'', .., '\''])
			{
				target = target[1..^1];
			}
		}
		if (target == "")
		{
			if (!OperatingSystem.IsWindows())
			{
				return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			}
			return null;
		}
		if (target == "~" || target.StartsWith("~/") || target.StartsWith("~\\"))
		{
			target = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + target[1..];
		}
		return Path.GetFullPath(Environment.ExpandEnvironmentVariables(target), current);
	}

	public static string Quote(ShellKind kind, string name)
	{
		if (Safe().IsMatch(name))
		{
			return name;
		}
		return kind switch
		{
			ShellKind.Cmd => "\"" + name + "\"", 
			ShellKind.Bash => "'" + name.Replace("'", "'\\''") + "'", 
			_ => QuotePowerShell(name), 
		};
	}

	public static async Task<int> RunAsync(ProcessStartInfo info, Action<string, bool> onLine, CancellationToken ct)
	{
		Stopwatch last;
		using (Process? process = Process.Start(info)!)
		{
			process.StandardInput.Close();
			last = Stopwatch.StartNew();
			Task readers = Task.WhenAll(ReadAsync(process.StandardOutput, isError: false), ReadAsync(process.StandardError, isError: true));
			try
			{
				await process.WaitForExitAsync(ct);
			}
			catch (OperationCanceledException)
			{
				try
				{
					process.Kill(entireProcessTree: true);
				}
				catch (InvalidOperationException)
				{
				}
				throw;
			}
			// Zbytek výstupu se teprve čte. Ticho se počítá až od konce programu, dřív mohl dlouho jen pracovat.
			// Čeká se jen do ticha, protože výstup může držet otevřený program spuštěný na pozadí.
			last.Restart();
			while (!readers.IsCompleted && last.ElapsedMilliseconds < 1000)
			{
				await Task.WhenAny(readers, Task.Delay(50, ct));
				// WhenAny zrušení neohlásí. Program na pozadí může psát pořád, takže by zastavit nešlo.
				ct.ThrowIfCancellationRequested();
			}
			_ = readers.ContinueWith((Task t) => t.Exception, TaskScheduler.Default);
			return process.ExitCode;
		}
		async Task ReadAsync(StreamReader reader, bool isError)
		{
			while (true)
			{
				string? text = await reader.ReadLineAsync(CancellationToken.None);
				if (text == null)
				{
					break;
				}
				last.Restart();
				text = Escape().Replace(text, "");
				// Z průběhu přepisovaného na místě jen poslední stav.
				onLine(text[(text.TrimEnd('\r').LastIndexOf('\r') + 1)..], isError);
			}
		}
	}

	[GeneratedRegex("^[A-Za-z]:$")]
	private static partial Regex Drive();

	[GeneratedRegex("^(?:cd|chdir)(?:\\s+/d)?(?=$|[\\s.\\\\/\"'~])\\s*([^&|;<>]*)$", RegexOptions.IgnoreCase)]
	private static partial Regex Cd();

	[GeneratedRegex("^[\\p{L}\\p{N}_.][\\p{L}\\p{N}_.\\-]*$")]
	private static partial Regex Safe();

	[GeneratedRegex("\\x1B(?:\\[[0-?]*[ -/]*[@-~]|\\][^\\x07\\x1B]*(?:\\x07|\\x1B\\\\)|[@-_])")]
	private static partial Regex Escape();
}
