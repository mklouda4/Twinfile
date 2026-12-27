using System.IO.Compression;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

/// <summary>Úprava vzdáleného souboru v místním editoru a nahrání zpět.</summary>
public sealed class RemoteEditTests : IDisposable
{
	private readonly TestFolder _t = new();

	private readonly RemoteFileSystem _remote = new();

	private DateTime _clock = TestFolder.Time;

	public RemoteEditTests()
	{
		_t.Write("server/f.txt", "original");
	}

	public void Dispose() => _t.Dispose();

	private Task<RemoteEdit> Start(IFileSystem? fs = null, string? path = null) =>
		RemoteEdit.StartAsync(fs ?? _remote, path ?? _t["server/f.txt"], async (entry, ct) =>
		{
			await using Stream source = await (fs ?? _remote).OpenReadAsync(entry.Path, ct);
			await LocalFileSystem.Instance.WriteAsync(_t["f.txt"], source, entry.ModifiedUtc, ct);
			return _t["f.txt"];
		});

	/// <summary>Uložení v editoru; čas se posouvá, aby test nezávisel na přesnosti disku.</summary>
	private void EditorSaves(string text) => _t.Write("f.txt", text, _clock = _clock.AddMinutes(1));

	[Fact]
	public async Task Saved_file_is_uploaded_once_it_settles()
	{
		RemoteEdit edit = await Start();
		Assert.False(edit.IsReadyToSave());
		Assert.False(edit.IsReadyToSave());

		EditorSaves("changed");
		Assert.True(edit.HasUnsaved);
		Assert.False(edit.IsReadyToSave());
		Assert.True(edit.IsReadyToSave());
		Assert.Equal(RemoteSave.Saved, await edit.SaveAsync(overwrite: false));

		Assert.Equal("changed", _t.Read("server/f.txt"));
		Assert.False(edit.HasUnsaved);
		Assert.False(edit.IsReadyToSave());
	}

	[Fact]
	public async Task Repeated_saves_do_not_conflict_with_own_upload()
	{
		RemoteEdit edit = await Start();
		foreach (string text in new[] { "one", "two!", "three" })
		{
			EditorSaves(text);
			Assert.Equal(RemoteSave.Saved, await edit.SaveAsync(overwrite: false));
			Assert.Equal(text, _t.Read("server/f.txt"));
		}
	}

	[Fact]
	public async Task Save_without_change_uploads_nothing()
	{
		RemoteEdit edit = await Start();
		_remote.OnWritten = _ => Assert.Fail("Nahrálo se, i když se obsah nezměnil.");

		EditorSaves("original");

		Assert.Equal(RemoteSave.Unchanged, await edit.SaveAsync(overwrite: false));
		Assert.False(edit.HasUnsaved);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Foreign_change_is_not_overwritten_without_consent(bool deleted)
	{
		RemoteEdit edit = await Start();
		if (deleted)
		{
			File.Delete(_t["server/f.txt"]);
		}
		else
		{
			_t.Write("server/f.txt", "foreign", TestFolder.Time.AddHours(1));
		}
		EditorSaves("mine");

		Assert.Equal(RemoteSave.Conflict, await edit.SaveAsync(overwrite: false));
		Assert.Equal(deleted ? [] : ["f.txt"], _t.Tree("server"));
		Assert.True(edit.HasUnsaved);

		Assert.Equal(RemoteSave.Saved, await edit.SaveAsync(overwrite: true));
		Assert.Equal("mine", _t.Read("server/f.txt"));
	}

	[Fact]
	public async Task Skipped_version_is_not_offered_again_but_stays_unsaved()
	{
		RemoteEdit edit = await Start();
		EditorSaves("mine");
		edit.Skip();
		Assert.False(edit.IsReadyToSave());
		Assert.False(edit.IsReadyToSave());
		Assert.True(edit.HasUnsaved);

		EditorSaves("mine again");
		Assert.False(edit.IsReadyToSave());
		Assert.True(edit.IsReadyToSave());
	}

	[Fact]
	public async Task Failed_upload_can_be_repeated_without_conflict()
	{
		RemoteEdit edit = await Start();
		EditorSaves("mine");
		_remote.OnWritten = path =>
		{
			File.WriteAllText(path, "mi");
			throw new IOException("spojení spadlo");
		};
		await Assert.ThrowsAsync<IOException>(() => edit.SaveAsync(overwrite: false));
		Assert.True(edit.HasUnsaved);

		_remote.OnWritten = _ => { };
		Assert.Equal(RemoteSave.Saved, await edit.SaveAsync(overwrite: false));
		Assert.Equal("mine", _t.Read("server/f.txt"));
	}

	[Fact]
	public async Task File_missing_during_editor_save_is_ignored()
	{
		RemoteEdit edit = await Start();
		File.Delete(_t["f.txt"]);
		Assert.False(edit.IsReadyToSave());
		Assert.False(edit.IsReadyToSave());
		Assert.False(edit.HasUnsaved);
	}

	[Fact]
	public async Task File_in_zip_can_be_edited()
	{
		using (ZipArchive archive = ZipFile.Open(_t["a.zip"], ZipArchiveMode.Create))
		{
			using StreamWriter writer = new(archive.CreateEntry("d/f.txt").Open());
			writer.Write("original");
		}
		ZipFileSystem zip = new(_t["a.zip"]);
		RemoteEdit edit = await Start(zip, "/d/f.txt");
		foreach (string text in new[] { "one", "two" })
		{
			EditorSaves(text);
			Assert.Equal(RemoteSave.Saved, await edit.SaveAsync(overwrite: false));
			using StreamReader reader = new(await zip.OpenReadAsync("/d/f.txt"));
			Assert.Equal(text, reader.ReadToEnd());
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Lost_connection_after_upload_is_not_a_foreign_change(bool foreignChange)
	{
		RemoteEdit edit = await Start();
		EditorSaves("mine");
		_remote.OnWritten = _ => _remote.OnFind = () => throw new IOException("spojení spadlo");
		Assert.Equal(RemoteSave.Saved, await edit.SaveAsync(overwrite: false));

		_remote.OnWritten = _ => { };
		_remote.OnFind = () => { };
		if (foreignChange)
		{
			_t.Write("server/f.txt", "foreign");
		}
		EditorSaves("mine again");

		Assert.Equal(foreignChange ? RemoteSave.Conflict : RemoteSave.Saved, await edit.SaveAsync(overwrite: false));
		Assert.Equal(foreignChange ? "foreign" : "mine again", _t.Read("server/f.txt"));
	}
}
