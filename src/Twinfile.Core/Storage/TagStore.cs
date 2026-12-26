using System;
using System.Collections.Generic;
using System.Linq;
using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Storage;

public sealed class TagStore(string path)
{
	private readonly Dictionary<string, TagColor> _tags = new Dictionary<string, TagColor>(JsonStore.Load<Dictionary<string, TagColor>>(path), OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

	private static string Key(IFileSystem fs, string p)
	{
		return fs.Id + "|" + p;
	}

	public TagColor? Get(IFileSystem fs, string p)
	{
		if (!_tags.TryGetValue(Key(fs, p), out var value))
		{
			return null;
		}
		return value;
	}

	public void Set(IFileSystem fs, IEnumerable<string> paths, TagColor? color)
	{
		foreach (string path in paths)
		{
			if (color.HasValue)
			{
				TagColor valueOrDefault = color.GetValueOrDefault();
				_tags[Key(fs, path)] = valueOrDefault;
			}
			else
			{
				_tags.Remove(Key(fs, path));
			}
		}
		Save();
	}

	public void Renamed(IFileSystem fs, string oldPath, string newPath)
	{
		string key = Key(fs, oldPath);
		List<KeyValuePair<string, TagColor>> list = _tags.Where((KeyValuePair<string, TagColor> t) => t.Key == key || t.Key.StartsWith(key + "/", StringComparison.Ordinal) || t.Key.StartsWith(key + "\\", StringComparison.Ordinal)).ToList();
		if (list.Count == 0)
		{
			return;
		}
		foreach (KeyValuePair<string, TagColor> item in list)
		{
			_tags.Remove(item.Key);
			Dictionary<string, TagColor> tags = _tags;
			string text = Key(fs, newPath);
			string key2 = item.Key;
			int length = key.Length;
			tags[text + key2.Substring(length, key2.Length - length)] = item.Value;
		}
		Save();
	}

	private void Save()
	{
		JsonStore.Save(path, _tags);
	}
}
