using System.Reflection;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using Twinfile.Core.FileSystems;

namespace Twinfile.Core.Tests;

/// <summary>Odkaz na SFTP se maže a přejmenovává sám, nikdy ne soubor nebo složka, na které vede.</summary>
public sealed class SftpLinkTests
{
	private readonly SortedDictionary<string, string> _server = new(StringComparer.Ordinal)
	{
		["/data"] = "dir", ["/data/dulezite.txt"] = "file", ["/data/pod"] = "dir",
		["/prace"] = "dir", ["/prace/slozka"] = "/data", ["/prace/soubor"] = "/data/dulezite.txt", ["/prace/bezny.txt"] = "file"
	};

	private readonly SftpFileSystem _fs;

	public SftpLinkTests() => _fs = Connect("test", "u");

	private SftpFileSystem Connect(string host, string user)
	{
		ISftpClient client = DispatchProxy.Create<ISftpClient, Client>();
		((Client)(object)client).Server = _server;
		return new SftpFileSystem(client, new SftpOptions(host, 22, user, null, null, null), host);
	}

	[Fact]
	public void Two_connections_to_one_server_are_the_same_storage()
	{
		Assert.Equal(_fs.StorageId, Connect("TEST", "u").StorageId);
		Assert.NotEqual(_fs.StorageId, Connect("test", "U").StorageId);
		Assert.NotEqual(_fs.StorageId, Connect("jiny", "u").StorageId);
	}

	[Theory]
	[InlineData("/prace/slozka", true)]
	[InlineData("/prace/soubor", false)]
	public async Task Deleting_a_link_keeps_its_target(string path, bool directory)
	{
		FileEntry link = (await _fs.FindAsync(path))!;
		Assert.True(link.IsLink);
		Assert.Equal(directory, link.IsDirectory);
		Assert.Equal(path, link.Path);

		await _fs.DeleteAsync(link);

		Assert.DoesNotContain(path, _server.Keys);
		Assert.Contains("/data/dulezite.txt", _server.Keys);
		Assert.Contains("/data/pod", _server.Keys);
	}

	[Fact]
	public async Task Deleting_a_folder_removes_links_inside_but_not_their_targets()
	{
		await _fs.DeleteAsync((await _fs.FindAsync("/prace"))!);

		Assert.Equal(["/data", "/data/dulezite.txt", "/data/pod"], _server.Keys);
	}

	[Fact]
	public async Task Renaming_a_link_keeps_its_target()
	{
		await _fs.RenameAsync((await _fs.FindAsync("/prace/soubor"))!, "/prace/jinak");

		Assert.Equal("/data/dulezite.txt", _server["/prace/jinak"]);
		Assert.DoesNotContain("/prace/soubor", _server.Keys);
		Assert.Contains("/data/dulezite.txt", _server.Keys);
	}

	[Fact]
	public async Task File_behind_a_linked_folder_is_not_a_link()
	{
		FileEntry file = (await _fs.FindAsync("/prace/slozka/dulezite.txt"))!;

		Assert.False(file.IsLink);
		Assert.Null(await _fs.FindAsync("/prace/neni"));
		Assert.False((await _fs.FindAsync("/prace/bezny.txt"))!.IsLink);
	}

	/// <summary>Chová se jako SSH.NET 2026.0.1: cestu v parametru vždy nejdřív rozbalí na skutečnou.</summary>
	public class Client : DispatchProxy
	{
		public SortedDictionary<string, string> Server = null!;

		public string Real(string path)
		{
			string real = "";
			foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
			{
				real += "/" + part;
				if (Server.TryGetValue(real, out string? target) && target.StartsWith('/'))
				{
					real = Real(target);
				}
			}
			return real == "" ? "/" : real;
		}

		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			switch (method!.Name)
			{
				case "get_IsConnected": return true;
				case "get_WorkingDirectory": return "/";
				case "GetAsync":
					string real = Real((string)args![0]!);
					return Server.ContainsKey(real) ? Task.FromResult(Item(real)) : Task.FromException<ISftpFile>(new SftpPathNotFoundException());
				case "ListDirectoryAsync": return List(Real((string)args![0]!));
				case "DeleteFileAsync": Remove(Real((string)args![0]!), directory: false); return Task.CompletedTask;
				case "DeleteDirectoryAsync": Remove(Real((string)args![0]!), directory: true); return Task.CompletedTask;
				case "RenameFileAsync": Move(Real((string)args![0]!), Real((string)args[1]!)); return Task.CompletedTask;
				default: throw new NotSupportedException(method.Name);
			}
		}

		private ISftpFile Item(string path)
		{
			ISftpFile file = Create<ISftpFile, ListedFile>();
			((ListedFile)(object)file).Set(this, path);
			return file;
		}

		private async IAsyncEnumerable<ISftpFile> List(string folder)
		{
			await Task.Yield();
			foreach (string path in Server.Keys.Where(k => k[..k.LastIndexOf('/')] == folder.TrimEnd('/')).ToList())
			{
				yield return Item(path);
			}
		}

		public void Remove(string path, bool directory)
		{
			if ((Server[path] == "dir") != directory || Server.Keys.Any(k => k.StartsWith(path + "/", StringComparison.Ordinal)))
			{
				throw new SshException("Failure");
			}
			Server.Remove(path);
		}

		public void Move(string from, string to)
		{
			Server[to] = Server[from];
			Server.Remove(from);
		}
	}

	public class ListedFile : DispatchProxy
	{
		private Client _client = null!;
		private string _path = "";

		public void Set(Client client, string path) => (_client, _path) = (client, path);

		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			string kind = _client.Server[_path];
			switch (method!.Name)
			{
				case "get_Name": return _path[(_path.LastIndexOf('/') + 1)..];
				case "get_FullName": return _path;
				case "get_IsDirectory": return kind == "dir";
				case "get_IsSymbolicLink": return kind.StartsWith('/');
				case "get_Length": return 1L;
				case "get_LastWriteTimeUtc": return TestFolder.Time;
				case "DeleteAsync": _client.Remove(_path, kind == "dir"); return Task.CompletedTask;
				case "MoveTo": _client.Move(_path, (string)args![0]!); return null;
				default: throw new NotSupportedException(method.Name);
			}
		}
	}
}
