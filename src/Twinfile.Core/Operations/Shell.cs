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
		ProcessStartInfo processStartInfo = new ProcessStartInfo(Program(kind))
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
			processStartInfo.Environment[CommandVariable] = command;
			processStartInfo.Arguments = "/d /v:on /s /c \"" + InSystem("chcp.com") + " 65001>nul & " + (IsUnc(directory) ? "pushd \"!" + DirectoryVariable + "!\" && " : "") + InSystem("cmd.exe") + " /d /s /c \"!" + CommandVariable + "!\"\"";
			if (IsUnc(directory))
			{
				processStartInfo.Environment[DirectoryVariable] = directory;
				processStartInfo.WorkingDirectory = Path.GetTempPath();
			}
			break;
		case ShellKind.Bash:
			processStartInfo.ArgumentList.Add("-c");
			processStartInfo.ArgumentList.Add(command);
			break;
		default:
		{
			string[] array = new string[3] { "-NoLogo", "-NonInteractive", "-Command" };
			foreach (string item in array)
			{
				processStartInfo.ArgumentList.Add(item);
			}
			processStartInfo.ArgumentList.Add("[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; " + command);
			break;
		}
		}
		return processStartInfo;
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
			ProcessStartInfo processStartInfo = new ProcessStartInfo("x-terminal-emulator")
			{
				WorkingDirectory = directory
			};
			if (command != null)
			{
				string[] array = new string[4]
				{
					"-e",
					"bash",
					"-c",
					command + "; exec bash"
				};
				foreach (string item in array)
				{
					processStartInfo.ArgumentList.Add(item);
				}
			}
			return processStartInfo;
		}
		ProcessStartInfo processStartInfo2 = new ProcessStartInfo(Program(kind))
		{
			WorkingDirectory = directory,
			UseShellExecute = true
		};
		if (kind == ShellKind.Cmd)
		{
			if (IsUnc(directory))
			{
				processStartInfo2.WorkingDirectory = Path.GetTempPath();
			}
			string text = (Enter(directory) + command).TrimEnd(new char[2] { ' ', '&' });
			if (text != "")
			{
				processStartInfo2.Arguments = "/s /k \"" + text + "\"";
			}
		}
		else if (command != null)
		{
			string[] array = new string[3] { "-NoExit", "-Command", command };
			foreach (string item2 in array)
			{
				processStartInfo2.ArgumentList.Add(item2);
			}
		}
		return processStartInfo2;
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
		string text;
		if (OperatingSystem.IsWindows() && Drive().IsMatch(command))
		{
			text = command + "\\";
		}
		else
		{
			Match match = Cd().Match(command);
			if (!match.Success)
			{
				return null;
			}
			text = match.Groups[1].Value.Trim();
			if ((text.StartsWith('"') && text.EndsWith('"') && text.Length > 1) || (text.StartsWith('\'') && text.EndsWith('\'') && text.Length > 1))
			{
				string text2 = text;
				text = text2.Substring(1, text2.Length - 1 - 1);
			}
		}
		if (text == "")
		{
			if (!OperatingSystem.IsWindows())
			{
				return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			}
			return null;
		}
		if (text == "~" || text.StartsWith("~/") || text.StartsWith("~\\"))
		{
			string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			string text2 = text;
			text = folderPath + text2.Substring(1, text2.Length - 1);
		}
		return Path.GetFullPath(Environment.ExpandEnvironmentVariables(text), current);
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
		using (Process process = Process.Start(info))
		{
			process.StandardInput.Close();
			last = Stopwatch.StartNew();
			Task[] buffer = new Task[2];
			buffer[0] = ReadAsync(process.StandardOutput, isError: false);
			buffer[1] = ReadAsync(process.StandardError, isError: true);
			Task readers = Task.WhenAll(buffer);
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
			while (!readers.IsCompleted && last.ElapsedMilliseconds < 400)
			{
				await Task.WhenAny(readers, Task.Delay(50, ct));
			}
			readers.ContinueWith((Task t) => t.Exception, TaskScheduler.Default);
			return process.ExitCode;
		}
		async Task ReadAsync(StreamReader reader, bool isError)
		{
			while (true)
			{
				string text = await reader.ReadLineAsync(CancellationToken.None);
				if (text == null)
				{
					break;
				}
				last.Restart();
				text = Escape().Replace(text, "");
				int num = text.TrimEnd('\r').LastIndexOf('\r');
				Action<string, bool> action = onLine;
				string arg;
				if (num < 0)
				{
					arg = text;
				}
				else
				{
					string text2 = text;
					int num2 = num + 1;
					arg = text2.Substring(num2, text2.Length - num2);
				}
				action(arg, isError);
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
