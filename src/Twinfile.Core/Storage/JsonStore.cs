using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Twinfile.Core.Storage;

public static class JsonStore
{
	private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
	{
		WriteIndented = true,
		Converters = { (JsonConverter)new JsonStringEnumConverter() }
	};

	/// <summary>Jiná složka s nastavením, například na flash disku nebo při měření. Taková aplikace běží vedle té běžné.</summary>
	public static string? CustomDirectory { get; } = Environment.GetEnvironmentVariable("TWINFILE_DATA") is { Length: > 0 } path ? Path.GetFullPath(path) : null;

	public static string DataDirectory => CustomDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "Twinfile");

	public static void ImportFrom(string oldDirectory, string newDirectory)
	{
		if (Directory.Exists(newDirectory) || !Directory.Exists(oldDirectory))
		{
			return;
		}
		Directory.CreateDirectory(newDirectory);
		string[] array = new string[2] { "settings.json", "tags.json" };
		foreach (string path in array)
		{
			if (File.Exists(Path.Combine(oldDirectory, path)))
			{
				File.Copy(Path.Combine(oldDirectory, path), Path.Combine(newDirectory, path));
			}
		}
	}

	public static T Load<T>(string path) where T : new()
	{
		if (!File.Exists(path))
		{
			return new T();
		}
		try
		{
			T val = JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options);
			return (val != null) ? val : new T();
		}
		catch (JsonException)
		{
			File.Copy(path, path + ".poskozeny", overwrite: true);
			return new T();
		}
	}

	public static void Save<T>(string path, T value)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		string text = path + ".tmp";
		File.WriteAllText(text, JsonSerializer.Serialize(value, Options));
		File.Move(text, path, overwrite: true);
	}
}
