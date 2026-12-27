using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Twinfile.Core.Operations;

/// <param name="Section">Podsložka s lomítky, například „Git/Větve“. Prázdná znamená hned v nabídce.</param>
public sealed record Script(string Path, string Section, string Name, ShellKind Kind);

/// <summary>
/// Vlastní skripty uživatele. Jsou to obyčejné soubory: sekce je podsložka, shell se pozná podle přípony,
/// takže stačí skript do složky i jen zkopírovat.
/// </summary>
public sealed class ScriptLibrary(string folder)
{
	/// <summary>Windows PowerShell i PowerShell 7 mají stejnou příponu, tahle je rozliší.</summary>
	private const string PwshExtension = ".pwsh.ps1";

	private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

	public string Folder => folder;

	public IReadOnlyList<Script> All()
	{
		if (!Directory.Exists(folder))
		{
			return [];
		}
		EnumerationOptions options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 8 };
		return Directory.EnumerateFiles(folder, "*", options).Select(Read).OfType<Script>()
			.OrderBy(s => s.Section, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Kind).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
	}

	private Script? Read(string path)
	{
		string file = Path.GetFileName(path);
		(ShellKind Kind, int Length)? type = Path.GetExtension(file).ToLowerInvariant() switch
		{
			".cmd" or ".bat" => (ShellKind.Cmd, 4),
			".ps1" when file.EndsWith(PwshExtension, StringComparison.OrdinalIgnoreCase) => (ShellKind.Pwsh, PwshExtension.Length),
			// Windows PowerShell jinde než na Windows není.
			".ps1" => (OperatingSystem.IsWindows() ? ShellKind.PowerShell : ShellKind.Pwsh, 4),
			".sh" => (ShellKind.Bash, 3),
			_ => null
		};
		if (type is not { } known || !Shell.Available.Contains(known.Kind))
		{
			return null;
		}
		string section = Path.GetRelativePath(folder, Path.GetDirectoryName(path)!).Replace(Path.DirectorySeparatorChar, '/');
		return new Script(path, section == "." ? "" : section, file[..^known.Length], known.Kind);
	}

	public static string ReadText(Script script)
	{
		byte[] data = File.ReadAllBytes(script.Path);
		try
		{
			using StreamReader reader = new StreamReader(new MemoryStream(data), new UTF8Encoding(false, throwOnInvalidBytes: true));
			return reader.ReadToEnd();
		}
		catch (DecoderFallbackException)
		{
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
			return Encoding.GetEncoding(1250).GetString(data);
		}
	}

	/// <summary>Uloží nový skript, nebo přepíše a případně přejmenuje či přesune <paramref name="old"/>. Cizí skript nikdy nepřepíše.</summary>
	public Script Save(Script? old, string section, string name, ShellKind kind, string text)
	{
		string directory = section.Split('/', '\\').Select(Clean).Where(part => part != "").Aggregate(folder, Path.Combine);
		string extension = old?.Kind == kind ? Path.GetFileName(old.Path)[old.Name.Length..] : Extension(kind);
		name = Clean(name) is { Length: > 0 } clean ? clean : "Skript";
		string path = Path.Combine(directory, name + extension);
		for (int i = 2; File.Exists(path) && !path.Equals(old?.Path, PathComparison); i++)
		{
			path = Path.Combine(directory, $"{name} ({i}){extension}");
		}
		Directory.CreateDirectory(directory);
		if (old != null && old.Path != path && File.Exists(old.Path))
		{
			File.Move(old.Path, path);
			RemoveEmptySections(old);
		}
		// Windows PowerShell pozná UTF-8 jen podle značky na začátku, cmd a bash by ji naopak četly jako příkaz.
		File.WriteAllText(path, text.ReplaceLineEndings(kind == ShellKind.Bash ? "\n" : Environment.NewLine), new UTF8Encoding(kind == ShellKind.PowerShell));
		return Read(path)!;
	}

	/// <summary>Podsložky, které po přesunu nebo smazání skriptu zůstaly prázdné.</summary>
	public void RemoveEmptySections(Script removed)
	{
		string root = Path.TrimEndingDirectorySeparator(folder);
		string? directory = Path.GetDirectoryName(removed.Path);
		while (directory != null && directory.Length > root.Length && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
		{
			Directory.Delete(directory);
			directory = Path.GetDirectoryName(directory);
		}
	}

	private static string Extension(ShellKind kind)
	{
		return kind switch
		{
			ShellKind.Cmd => ".cmd",
			ShellKind.PowerShell => ".ps1",
			ShellKind.Pwsh => PwshExtension,
			_ => ".sh"
		};
	}

	/// <summary>Znaky, které v názvu souboru být nemůžou, nahradí, ať se kvůli nim nikdo nemusí ptát.</summary>
	private static string Clean(string name)
	{
		return string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
	}
}
