using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Twinfile.Core.Git;

public sealed class GitSnapshot
{
	private readonly Dictionary<string, GitState> _files = new Dictionary<string, GitState>(PathComparer);

	private readonly Dictionary<string, GitState> _directories = new Dictionary<string, GitState>(PathComparer);

	private readonly List<string> _untrackedDirectories = new List<string>();

	private static StringComparer PathComparer
	{
		get
		{
			if (!OperatingSystem.IsLinux())
			{
				return StringComparer.OrdinalIgnoreCase;
			}
			return StringComparer.Ordinal;
		}
	}

	public required string Root { get; init; }

	public string Branch { get; private set; } = "";

	/// <summary>Větev na serveru, se kterou je tahle spojená.</summary>
	public string? Upstream { get; private set; }

	public List<GitChange> Changes { get; } = new List<GitChange>();

	public int Ahead { get; private set; }

	public int Behind { get; private set; }

	public int ChangedCount => _files.Count + _untrackedDirectories.Count;

	public GitState For(string fullPath, bool isDirectory)
	{
		if (_files.TryGetValue(fullPath, out var state))
		{
			return state;
		}
		if (isDirectory && _directories.TryGetValue(fullPath, out state))
		{
			return state;
		}
		string? parent = fullPath;
		while (parent != null && parent.Length > Root.Length)
		{
			if (_untrackedDirectories.Contains(parent, PathComparer))
			{
				return GitState.Untracked;
			}
			parent = Path.GetDirectoryName(parent);
		}
		return GitState.None;
	}

	private void Add(string relative, GitState state, bool inWorkTree, string? oldPath = null)
	{
		Changes.Add(new GitChange(relative, oldPath, state, inWorkTree));
		string path = Path.Combine(Root, relative.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
		if (relative.EndsWith('/'))
		{
			_untrackedDirectories.Add(path);
		}
		else
		{
			_files[path] = state;
		}
		string? parent = Path.GetDirectoryName(path);
		while (parent != null && parent.Length >= Root.Length)
		{
			_directories[parent] = ((state == GitState.Conflicted || _directories.GetValueOrDefault(parent) == GitState.Conflicted) ? GitState.Conflicted : GitState.Modified);
			parent = Path.GetDirectoryName(parent);
		}
	}

	public static GitSnapshot Parse(string root, string output)
	{
		GitSnapshot snapshot = new GitSnapshot
		{
			Root = Path.GetFullPath(root)
		};
		string[] records = output.Split('\0');
		for (int i = 0; i < records.Length; i++)
		{
			string record = records[i];
			if (record.Length < 2)
			{
				continue;
			}
			switch (record[0])
			{
			case '#':
				if (record.StartsWith("# branch.head "))
				{
					snapshot.Branch = record["# branch.head ".Length..];
				}
				else if (record.StartsWith("# branch.upstream "))
				{
					snapshot.Upstream = record["# branch.upstream ".Length..];
				}
				else if (record.StartsWith("# branch.ab "))
				{
					string[] counts = record["# branch.ab ".Length..].Split(' ');
					snapshot.Ahead = int.Parse(counts[0]);
					snapshot.Behind = -int.Parse(counts[1]);
				}
				break;
			case '1':
				snapshot.Add(record.Split(' ', 9)[8], FromCode(record.Substring(2, 2)), record[3] != '.');
				break;
			case '2':
				snapshot.Add(record.Split(' ', 10)[9], GitState.Renamed, record[3] != '.', records[++i]);
				break;
			case 'u':
				snapshot.Add(record.Split(' ', 11)[10], GitState.Conflicted, inWorkTree: true);
				break;
			case '?':
				snapshot.Add(record[2..], GitState.Untracked, inWorkTree: true);
				break;
			}
		}
		return snapshot;
	}

	private static GitState FromCode(string xy)
	{
		if (xy.Contains('D'))
		{
			return GitState.Deleted;
		}
		return xy[0] == 'A' ? GitState.Added : GitState.Modified;
	}
}
