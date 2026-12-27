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
		string[] parts = (from p in key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
			where p != "."
			select p).ToArray();
		if (parts.Length == 0 || parts.Contains(".."))
		{
			return false;
		}
		Node node = _root;
		for (int i = 0; i < parts.Length; i++)
		{
			string path = UnixPath.Combine(node.Entry.Path, parts[i]);
			if (i == parts.Length - 1 && !isDirectory)
			{
				node.Children[parts[i]] = new Node(new FileEntry(parts[i], path, IsDirectory: false, size, modifiedUtc), key, new Dictionary<string, Node>());
				return true;
			}
			if (!node.Children.TryGetValue(parts[i], out Node? child) || !child.Entry.IsDirectory)
			{
				child = (node.Children[parts[i]] = NewDirectory(parts[i], path, modifiedUtc));
			}
			node = child;
		}
		return true;
	}

	private Node? Get(string path)
	{
		Node node = _root;
		foreach (string key in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			if (!node.Children.TryGetValue(key, out Node? next))
			{
				return null;
			}
			node = next;
		}
		return node;
	}

	public FileEntry? Find(string path)
	{
		return Get(path)?.Entry;
	}

	public IReadOnlyList<FileEntry> List(string path)
	{
		Node? node = Get(path);
		if (node is null || !node.Entry.IsDirectory)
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
