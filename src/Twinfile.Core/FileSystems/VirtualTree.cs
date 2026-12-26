using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class VirtualTree
{
	private sealed record Node(FileEntry Entry, string? Key, Dictionary<string, Node> Children);

	private readonly Node _root = NewDirectory("", "/", DateTime.UnixEpoch);

	private static Node NewDirectory(string name, string path, DateTime modified)
	{
		return new Node(new FileEntry(name, path, IsDirectory: true, 0L, modified), null, new Dictionary<string, Node>(StringComparer.Ordinal));
	}

	public bool Add(string key, bool isDirectory, long size, DateTime modifiedUtc)
	{
		string[] array = (from p in key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
			where p != "."
			select p).ToArray();
		if (array.Length == 0 || array.Contains(".."))
		{
			return false;
		}
		Node node = _root;
		for (int num = 0; num < array.Length; num++)
		{
			string path = UnixPath.Combine(node.Entry.Path, array[num]);
			if (num == array.Length - 1 && !isDirectory)
			{
				node.Children[array[num]] = new Node(new FileEntry(array[num], path, IsDirectory: false, size, modifiedUtc), key, new Dictionary<string, Node>());
				return true;
			}
			if (!node.Children.TryGetValue(array[num], out Node value) || !value.Entry.IsDirectory)
			{
				value = (node.Children[array[num]] = NewDirectory(array[num], path, modifiedUtc));
			}
			node = value;
		}
		return true;
	}

	private Node? Get(string path)
	{
		Node value = _root;
		string[] array = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
		foreach (string key in array)
		{
			if (!value.Children.TryGetValue(key, out value))
			{
				return null;
			}
		}
		return value;
	}

	public FileEntry? Find(string path)
	{
		return Get(path)?.Entry;
	}

	public IReadOnlyList<FileEntry> List(string path)
	{
		Node node = Get(path);
		if ((object)node == null || !node.Entry.IsDirectory)
		{
			throw new DirectoryNotFoundException(L.F($"Složka {path} v archivu není."));
		}
		return node.Children.Values.Select((Node n) => n.Entry).ToList();
	}

	public string GetKey(string path)
	{
		return Get(path)?.Key ?? throw new FileNotFoundException(L.F($"Soubor {path} v archivu není."));
	}
}
