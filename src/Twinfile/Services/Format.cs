using System;
using System.Globalization;
using Twinfile.Core.Localization;

namespace Twinfile.App.Services;

public static class Format
{
	public static CultureInfo Culture => L.Culture;

	public static string Size(long bytes)
	{
		if (bytes < 1024)
		{
			return bytes.ToString(Culture) + " B";
		}
		double value = bytes;
		string[] units = ["kB", "MB", "GB", "TB", "PB"];
		int unit = -1;
		do
		{
			value /= 1024.0;
			unit++;
		}
		while (value >= 1024.0 && unit < units.Length - 1);
		return value.ToString(value < 10.0 ? "0.0" : "#,0", Culture) + " " + units[unit];
	}

	public static string Date(DateTime utc)
	{
		return utc == DateTime.UnixEpoch ? "" : utc.ToLocalTime().ToString(L.Language == "cs" ? "dd.MM.yyyy HH:mm" : "dd/MM/yyyy HH:mm", Culture);
	}

	public static string Count(int n, string one, string few, string many)
	{
		string czech = n switch
		{
			1 => one,
			2 or 3 or 4 => few,
			_ => many
		};
		return n.ToString("#,0", Culture) + " " + L.T(czech);
	}

	public static string Files(int n)
	{
		return Count(n, "soubor", "soubory", "souborů");
	}

	public static string Items(int n)
	{
		return Count(n, "položka", "položky", "položek");
	}
}
