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
		double num = bytes;
		string[] array = new string[5] { "kB", "MB", "GB", "TB", "PB" };
		int num2 = -1;
		do
		{
			num /= 1024.0;
			num2++;
		}
		while (num >= 1024.0 && num2 < array.Length - 1);
		return num.ToString((num < 10.0) ? "0.0" : "#,0", Culture) + " " + array[num2];
	}

	public static string Date(DateTime utc)
	{
		if (!(utc == DateTime.UnixEpoch))
		{
			return utc.ToLocalTime().ToString((L.Language == "cs") ? "dd.MM.yyyy HH:mm" : "dd/MM/yyyy HH:mm", Culture);
		}
		return "";
	}

	public static string Count(int n, string one, string few, string many)
	{
		string text = n.ToString("#,0", Culture);
		string czech;
		switch (n)
		{
		default:
			czech = many;
			break;
		case 2:
		case 3:
		case 4:
			czech = few;
			break;
		case 1:
			czech = one;
			break;
		}
		return text + " " + L.T(czech);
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
