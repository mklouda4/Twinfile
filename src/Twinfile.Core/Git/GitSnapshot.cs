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
		if (_files.TryGetValue(fullPath, out var value))
		{
			return value;
		}
		if (isDirectory && _directories.TryGetValue(fullPath, out value))
		{
			return value;
		}
		string text = fullPath;
		while (text != null && text.Length > Root.Length)
		{
			if (_untrackedDirectories.Contains(text, PathComparer))
			{
				return GitState.Untracked;
			}
			text = Path.GetDirectoryName(text);
		}
		return GitState.None;
	}

	private void Add(string relative, GitState state, bool inWorkTree, string? oldPath = null)
	{
		Changes.Add(new GitChange(relative, oldPath, state, inWorkTree));
		string text = Path.Combine(Root, relative.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
		if (relative.EndsWith('/'))
		{
			_untrackedDirectories.Add(text);
		}
		else
		{
			_files[text] = state;
		}
		string directoryName = Path.GetDirectoryName(text);
		while (directoryName != null && directoryName.Length >= Root.Length)
		{
			_directories[directoryName] = ((state == GitState.Conflicted || _directories.GetValueOrDefault(directoryName) == GitState.Conflicted) ? GitState.Conflicted : GitState.Modified);
			directoryName = Path.GetDirectoryName(directoryName);
		}
	}

	public static GitSnapshot Parse(string root, string output)
	{
		GitSnapshot gitSnapshot = new GitSnapshot
		{
			Root = Path.GetFullPath(root)
		};
		string[] array = output.Split('\0');
		for (int i = 0; i < array.Length; i++)
		{
			string text = array[i];
			if (text.Length < 2)
			{
				continue;
			}
			switch (text[0])
			{
			case '#':
				if (text.StartsWith("# branch.head "))
				{
					string text2 = text;
					gitSnapshot.Branch = text2.Substring(14, text2.Length - 14);
				}
				else if (text.StartsWith("# branch.upstream "))
				{
					gitSnapshot.Upstream = text["# branch.upstream ".Length..];
				}
				else if (text.StartsWith("# branch.ab "))
				{
					string text2 = text;
					string[] array2 = text2.Substring(12, text2.Length - 12).Split(' ');
					gitSnapshot.Ahead = int.Parse(array2[0]);
					gitSnapshot.Behind = -int.Parse(array2[1]);
				}
				break;
			case '1':
				gitSnapshot.Add(text.Split(' ', 9)[8], FromCode(text.Substring(2, 2)), text[3] != '.');
				break;
			case '2':
				gitSnapshot.Add(text.Split(' ', 10)[9], GitState.Renamed, text[3] != '.', array[++i]);
				break;
			case 'u':
				gitSnapshot.Add(text.Split(' ', 11)[10], GitState.Conflicted, inWorkTree: true);
				break;
			case '?':
			{
				string text2 = text;
				gitSnapshot.Add(text2.Substring(2, text2.Length - 2), GitState.Untracked, inWorkTree: true);
				break;
			}
			}
		}
		return gitSnapshot;
	}

	private static GitState FromCode(string xy)
	{
		if (!xy.Contains('D'))
		{
			if (xy[0] != 'A')
			{
				return GitState.Modified;
			}
			return GitState.Added;
		}
		return GitState.Deleted;
	}
}
