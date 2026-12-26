using System;
using System.Collections.Generic;
using System.IO;

namespace Twinfile.App.Services;

/// <summary>Převede argument z příkazové řádky na existující složku.</summary>
public static class StartPath
{
	public static string? Parse(IReadOnlyList<string> args)
	{
		return args.Count == 0 ? null : Resolve(args[0]);
	}

	public static string? Resolve(string argument)
	{
		string path = Clean(argument);
		if (path == "")
		{
			return null;
		}
		try
		{
			path = Path.GetFullPath(path);
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
		{
			return null;
		}
		if (Directory.Exists(path))
		{
			return path;
		}
		return File.Exists(path) ? Path.GetDirectoryName(path) : null;
	}

	/// <summary>
	/// Windows předá "D:\" jako D:" – lomítko před uvozovkou ji zruší jako konec argumentu.
	/// Samotné D: by navíc znamenalo aktuální složku na disku, ne jeho kořen.
	/// </summary>
	public static string Clean(string argument)
	{
		string path = argument.Trim().Trim('"');
		return path.Length == 2 && path[1] == ':' && char.IsAsciiLetter(path[0]) ? path + "\\" : path;
	}
}
