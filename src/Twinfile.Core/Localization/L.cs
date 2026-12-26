using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Twinfile.Core.Localization;

public static class L
{
	public sealed class Text(string key) : INotifyPropertyChanged
	{
		public string Value => T(key);

		public event PropertyChangedEventHandler? PropertyChanged;

		internal void Refresh()
		{
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Value"));
		}
	}

	private static readonly Dictionary<string, Text> Bound = new Dictionary<string, Text>();

	private static IReadOnlyDictionary<string, string> _texts = new Dictionary<string, string>();

	public static readonly IReadOnlyList<(string Code, string Name)> Available = new (string, string)[2]
	{
		("cs", "Čeština"),
		("en", "English")
	};

	public static string Language { get; private set; } = "cs";

	public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("cs-CZ");

	public static event Action? Changed;

	public static void Use(string? code)
	{
		if (string.IsNullOrEmpty(code) || Available.All(((string Code, string Name) a) => a.Code != code))
		{
			string twoLetterISOLanguageName = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
			bool flag = ((twoLetterISOLanguageName == "cs" || twoLetterISOLanguageName == "sk") ? true : false);
			code = (flag ? "cs" : "en");
		}
		if (code == Language)
		{
			return;
		}
		_texts = Load(code);
		Language = code;
		Culture = CultureInfo.GetCultureInfo((code == "cs") ? "cs-CZ" : "en-GB");
		foreach (Text value in Bound.Values)
		{
			value.Refresh();
		}
		Changed?.Invoke();
	}

	public static IReadOnlyDictionary<string, string> Load(string code)
	{
		if (code == "cs")
		{
			return new Dictionary<string, string>();
		}
		using Stream utf8Json = typeof(L).Assembly.GetManifestResourceStream("Twinfile.Languages." + code + ".json");
		return JsonSerializer.Deserialize<Dictionary<string, string>>(utf8Json);
	}

	public static string N(string czech)
	{
		return czech;
	}

	public static string T(string czech)
	{
		return _texts.GetValueOrDefault(czech, czech);
	}

	public static string F(FormattableString czech)
	{
		return string.Format(Culture, T(czech.Format), czech.GetArguments());
	}

	public static Text Bind(string czech)
	{
		if (!Bound.TryGetValue(czech, out Text value))
		{
			value = (Bound[czech] = new Text(czech));
		}
		return value;
	}
}
