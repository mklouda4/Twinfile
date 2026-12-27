using System.Diagnostics;

namespace Twinfile.Core.Tests;

/// <summary>Číslo verze a novinky z commitů, viz version.ps1 v kořeni repozitáře.</summary>
public sealed class ChangelogTests : IDisposable
{
    private readonly TestFolder _t = new();

    public ChangelogTests()
    {
        _t.MakeDirectory("src/Twinfile.Core");
        File.Copy(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../version.ps1")), _t["version.ps1"]);
        File.WriteAllText(_t["VERSION"], "0.9\n");
        Git("init", "-q");
        Commit("Základ");
        Commit("Verze 0.13.0, příkazová řádka", "- Háčky zůstanou.\n\nCo-Authored-By: někdo");
    }

    public void Dispose()
    {
        // Git ukládá objekty jen pro čtení a ty by nešly smazat.
        foreach (string file in Directory.GetFiles(_t[".git"], "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        _t.Dispose();
    }

    [Fact]
    public void Version_and_news_come_from_commits()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        Commit("Opravit pád při startu");
        Commit("Úklid kódu");
        Assert.Equal("0.9.4", Version());
        Release fix = Read()[0];
        Assert.Equal(["Opravit pád při startu"], fix.Changes.Select(c => c.Title));

        // Vydané je i to, co má štítek.
        File.WriteAllText(_t["VERSION"], "1.9");
        Git("tag", "v1.9.4");
        Assert.Equal("1.9.4", Version());

        Commit("Nová záložka");
        Commit("Opravit překlep");
        Assert.Equal("1.9.6", Version());
        IReadOnlyList<Release> all = Read();
        Assert.Equal(["1.9.6", "1.9.4", "0.13.0"], all.Select(r => r.Version));
        Assert.Equal(["Opravit překlep", "Nová záložka"], all[0].Changes.Select(c => c.Title));
        Assert.Equal("Příkazová řádka", all[2].Changes[0].Title);
        Assert.Equal(["Háčky zůstanou."], all[2].Changes[0].Details);
        Assert.Equal("- **Opravit překlep**\n- **Nová záložka**\n", _t.Read("notes.md"));
    }

    [Fact]
    public void Number_carries_over()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        for (int i = 0; i < 18; i++)
        {
            Commit("Další");
        }
        Assert.Equal("1.0.0", Version());
    }

    private IReadOnlyList<Release> Read()
    {
        using FileStream json = File.OpenRead(_t["src/Twinfile.Core/changelog.json"]);
        return Changelog.Read(json);
    }

    private string Version() => Run("powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", _t["version.ps1"], "-Notes", _t["notes.md"]).Trim();

    private void Commit(string title, string body = "") => Git("-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "--allow-empty", "-m", title, "-m", body);

    private void Git(params string[] arguments) => Run("git", arguments);

    private string Run(string program, params string[] arguments)
    {
        ProcessStartInfo info = new(program, arguments) { WorkingDirectory = _t.Root, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        using Process process = Process.Start(info)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error.Result);
        return output;
    }
}
