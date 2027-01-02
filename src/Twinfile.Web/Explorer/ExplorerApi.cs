using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using Renci.SshNet.Common;
using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;
using Twinfile.Web.Files;

namespace Twinfile.Web.Explorer;

public sealed record CopyRequest(string[]? Paths, string? Target, bool Move, bool Duplicate = false);

public sealed record DeleteRequest(string[]? Paths, bool Permanent);

public sealed record NameRequest(string? Path, string? Name);

public sealed record PathsRequest(string[]? Paths);

public sealed record LanguageRequest(string? Code);

public sealed record AnswerRequest(int Question, ConflictChoice Choice, bool All);

public sealed record ListItem(string Name, bool Dir, long Size, DateTime Time, bool Hidden, bool Link, bool Archive);

public static class ExplorerApi
{
    /// <summary>
    /// Měnit něco smí jen vlastní stránka: cizí web tuto hlavičku nepřidá, aniž by se prohlížeč nejdřív zeptal
    /// serveru, a ten to nepovolí.
    /// </summary>
    public const string Header = "X-Twinfile";

    public const string LanguageCookie = "Twinfile-Language";

    private const int PreviewLimit = 16 * 1024 * 1024;

    private static SidebarView View(Sidebar sidebar, Servers servers)
    {
        SidebarView view = sidebar.View();
        return view with { Servers = [.. view.Servers.Select(s => s with { Connected = servers.IsConnected(s.Name) })] };
    }

    /// <param name="shared">Web na serveru: jen přidané servery, bez místních disků, Gitu a příkazové řádky.</param>
    public static void MapExplorer(this WebApplication app, bool shared)
    {
        // Na serveru je víc uživatelů, musí jít dohledat, kdo co udělal.
        void Log(HttpContext context, string action, IEnumerable<string> paths, string? target = null)
        {
            if (shared)
            {
                app.Logger.LogInformation("{Action}: {Paths}{Target}, uživatel {User}", action, string.Join(", ", paths), target == null ? "" : " → " + target, context.User.Identity?.Name);
            }
        }

        ConcurrentDictionary<string, string[]> downloads = new();
        RouteGroupBuilder api = app.MapGroup("/api").AddEndpointFilter(async (context, next) =>
        {
            HttpRequest request = context.HttpContext.Request;
            if (!HttpMethods.IsGet(request.Method) && request.Headers[Header] != "1")
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try
            {
                return await next(context);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException or Win32Exception
                or SshException or SocketException or HttpRequestException or TimeoutException)
            {
                return Results.Json(new { error = ex.Message, server = (ex as NotConnectedException)?.Server }, statusCode: StatusCodes.Status400BadRequest);
            }
        });

        api.MapGet("/places", (Places places) => Task.Run(places.All));

        MapSidebar(api, Log);
        if (!shared)
        {
            api.MapGit();
            api.MapShell();
            api.MapPost("/language", (LanguageRequest request, HttpContext context) =>
            {
                if (L.Available.All(a => a.Code != request.Code))
                {
                    return Results.BadRequest();
                }
                context.Response.Cookies.Append(LanguageCookie, request.Code!, new CookieOptions { HttpOnly = true, SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict, IsEssential = true, MaxAge = TimeSpan.FromDays(400) });
                L.Use(request.Code);
                return Results.NoContent();
            });
        }

        api.MapGet("/list", async (string? path, Places places, CancellationToken ct) =>
        {
            Location location = places.Parse(path);
            IReadOnlyList<FileEntry> entries = await location.FileSystem.ListAsync(location.Path, ct);
            bool local = location.FileSystem is LocalFileSystem;
            return new
            {
                path = Places.Format(location.FileSystem, location.Path),
                parent = Places.Parent(location),
                parts = Places.Parts(location),
                separator = local ? Path.DirectorySeparatorChar : '/',
                canWrite = location.FileSystem.CanWrite,
                recycle = RecycleBin.IsAvailable(location),
                measureAll = local && LocalFileSystem.IsOnFixedDisk(location.Path) && places.FolderSizes,
                items = entries.Select(e => new ListItem(e.Name, e.IsDirectory, e.Size, e.ModifiedUtc, e.IsHidden, e.IsLink, local && !e.IsDirectory && Archives.TryOpen(e.Path) != null))
            };
        });

        api.MapGet("/size", async (string? path, Places places, CancellationToken ct) =>
        {
            Location folder = places.Parse(path);
            if (folder.FileSystem is not LocalFileSystem && folder.FileSystem.ArchivePath == null)
            {
                throw new ExplorerException(L.T("Na serveru se velikost složek nepočítá."));
            }
            FolderTotal total = await FolderSize.MeasureAsync(folder.FileSystem, [new FileEntry("", folder.Path, true, 0, default)], null, ct);
            return new { bytes = total.Bytes, partial = total.Unreadable > 0 };
        });

        api.MapGet("/folders", async (string? path, Places places, CancellationToken ct) =>
        {
            Location location = places.Parse(path);
            return (await location.FileSystem.ListAsync(location.Path, ct)).Where(e => e.IsDirectory && !e.IsHidden)
                .Select(e => new { name = e.Name, path = Places.Format(location.FileSystem, e.Path) });
        });

        api.MapGet("/preview", async (string path, long? from, Places places, CancellationToken ct) =>
        {
            Location file = places.Parse(path);
            await using Stream stream = await file.FileSystem.OpenReadAsync(file.Path, ct);
            if (stream.CanSeek)
            {
                return Results.Ok(new { size = stream.Length, preview = await Preview.ReadAsync(stream, from ?? 0, ct) });
            }
            // V archivu se nedá skákat, proto se soubor přečte do paměti.
            long size = (await file.FileSystem.FindAsync(file.Path, ct))?.Size ?? 0;
            if (size > PreviewLimit)
            {
                throw new ExplorerException(L.T("Soubor je na náhled odsud moc velký. Zkopíruj ho nebo stáhni."));
            }
            MemoryStream memory = new();
            byte[] buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                // Velikost zapsaná v archivu nemusí být pravda.
                if (memory.Length + read > PreviewLimit)
                {
                    throw new ExplorerException(L.T("Soubor je na náhled odsud moc velký. Zkopíruj ho nebo stáhni."));
                }
                memory.Write(buffer, 0, read);
            }
            return Results.Ok(new { size = memory.Length, preview = await Preview.ReadAsync(memory, from ?? 0, ct) });
        });

        api.MapGet("/image", async (string path, Places places, CancellationToken ct) =>
        {
            Location file = places.Parse(path);
            return Preview.ImageType(file.Path) is { } type
                ? Results.File(await file.FileSystem.OpenReadAsync(file.Path, ct), type)
                : Results.NotFound();
        });

        // Vybraných cest může být víc, než se vejde do adresy, proto se nejdřív pošlou a pak stáhnou pod číslem.
        api.MapPost("/download", async (PathsRequest request, Places places, CancellationToken ct) =>
        {
            await places.FindAsync(request.Paths, ct);
            string id = Guid.NewGuid().ToString("N");
            downloads[id] = request.Paths!;
            _ = Task.Delay(TimeSpan.FromMinutes(1), CancellationToken.None).ContinueWith(_ => downloads.TryRemove(id, out string[]? _), TaskScheduler.Default);
            return new { id };
        });

        api.MapGet("/download/{id}", async (string id, Places places, Servers servers, HttpContext context, CancellationToken ct) =>
        {
            if (!downloads.TryGetValue(id, out string[]? paths))
            {
                return Results.NotFound();
            }
            (Location folder, IReadOnlyList<FileEntry> entries) = await places.FindAsync(paths, ct);
            Log(context, "Stažení", paths);
            Servers.Work work = servers.Use(L.F($"Stahuji {What(entries)}"), ct, folder.FileSystem);
            // Odpojení serveru stahování přeruší; prohlížeč pozná, že soubor není celý.
            context.Response.RegisterForDispose(work.Token.Register(context.Abort));
            context.Response.RegisterForDispose(work);
            ct = work.Token;
            if (entries is [{ IsDirectory: false } file])
            {
                Stream stream = await folder.FileSystem.OpenReadAsync(file.Path, ct);
                return Results.File(stream, "application/octet-stream", file.Name, file.ModifiedUtc, enableRangeProcessing: stream.CanSeek);
            }
            string name = entries.Count == 1 ? entries[0].Name : Path.GetFileName(folder.Path.TrimEnd('/', '\\'));
            ContentDispositionHeaderValue disposition = new("attachment");
            disposition.SetHttpFileName((name is "" ? "soubory" : name) + ".zip");
            context.Response.ContentType = "application/zip";
            context.Response.Headers.ContentDisposition = disposition.ToString();
            // Hlavičky prázdných složek zapisuje ZipArchive synchronně, obsah souborů ne.
            if (context.Features.Get<IHttpBodyControlFeature>() is { } control)
            {
                control.AllowSynchronousIO = true;
            }
            await ZipDownload.WriteAsync(context.Response.Body, folder.FileSystem, entries, ct);
            return Results.Empty;
        });

        api.MapPost("/copy", async (CopyRequest request, Places places, Jobs jobs, HttpContext context, CancellationToken ct) =>
        {
            (Location from, IReadOnlyList<FileEntry> entries) = await places.FindAsync(request.Paths, ct);
            Location target = places.Parse(request.Target);
            RequireWritable(target);
            if (request.Move)
            {
                RequireWritable(from);
            }
            if (await target.FileSystem.FindAsync(target.Path, ct) is not { IsDirectory: true } && target.Path != target.FileSystem.Root)
            {
                throw new ExplorerException(L.T("Cílová složka neexistuje."));
            }
            bool same = !request.Move && CopyEngine.AnyInPlace(from, entries, target);
            if (same && !request.Duplicate)
            {
                // Stránka se zeptá a pošle požadavek znovu s Duplicate.
                return Results.Ok(new { same });
            }
            Log(context, request.Move ? "Přesun" : "Kopírování", request.Paths!, request.Target);
            string title = request.Move ? L.F($"Přesouvám {What(entries)}") : L.F($"Kopíruji {What(entries)}");
            return Results.Ok(new { id = jobs.Start(title, async (progress, ask, stop) => await new CopyEngine(ask).RunAsync(same ? await CopyEngine.DuplicatesAsync(from, entries, target, stop) : CopyEngine.Items(from, entries, target), request.Move, progress, stop), from.FileSystem, target.FileSystem) });
        });

        api.MapPost("/delete", async (DeleteRequest request, Places places, Jobs jobs, HttpContext context, CancellationToken ct) =>
        {
            (Location folder, IReadOnlyList<FileEntry> entries) = await places.FindAsync(request.Paths, ct);
            RequireWritable(folder);
            // Bez výslovného souhlasu se nikdy nesmaže natrvalo.
            if (!request.Permanent && !RecycleBin.IsAvailable(folder))
            {
                throw new ExplorerException(L.T("Tady koš není, položky jde smazat jen natrvalo."));
            }
            Log(context, request.Permanent ? "Smazání natrvalo" : "Smazání do koše", request.Paths!);
            return new { id = jobs.Start(L.F($"Mažu {What(entries)}"), (_, _, stop) => DeleteAsync(folder.FileSystem, entries, request.Permanent, stop), folder.FileSystem) };
        });

        api.MapPost("/folder", async (NameRequest request, Places places, CancellationToken ct) =>
        {
            Location parent = places.Parse(request.Path);
            string name = NewName(parent, request.Name);
            await RequireFreeAsync(parent.Child(name), ct);
            await parent.FileSystem.CreateDirectoryAsync(parent.Child(name).Path, ct);
            return new { name };
        });

        api.MapPost("/rename", async (NameRequest request, Places places, HttpContext context, CancellationToken ct) =>
        {
            (Location folder, IReadOnlyList<FileEntry> entries) = await places.FindAsync(request.Path == null ? null : [request.Path], ct);
            string name = NewName(folder, request.Name);
            if (name == entries[0].Name)
            {
                return new { name };
            }
            // Změna jen velikosti písmen najde na Windows tentýž soubor.
            if (!folder.FileSystem.NameComparer.Equals(name, entries[0].Name))
            {
                await RequireFreeAsync(folder.Child(name), ct);
            }
            Log(context, "Přejmenování", [request.Path!], name);
            await folder.FileSystem.RenameAsync(entries[0], folder.Child(name).Path, ct);
            return new { name };
        });

        api.MapPost("/upload/check", async (UploadNames request, Places places, CancellationToken ct) =>
        {
            Location target = places.Parse(request.Path);
            RequireWritable(target);
            return await Uploads.FindExistingAsync(target, request.Names ?? [], ct);
        });

        api.MapPost("/upload/folders", async (UploadNames request, Places places, CancellationToken ct) =>
        {
            Location target = places.Parse(request.Path);
            RequireWritable(target);
            foreach (string name in request.Names ?? [])
            {
                await Uploads.CreateFolderAsync(target, name, ct);
            }
            return Results.NoContent();
        });

        // Tělo je přímo obsah souboru, takže se nikam neukládá dvakrát a na velikosti nezáleží.
        api.MapPost("/upload", async (string path, string name, UploadMode mode, DateTimeOffset? time, Places places, Servers servers, HttpRequest request, CancellationToken ct) =>
        {
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = null;
            }
            Location target = places.Parse(path);
            RequireWritable(target);
            Log(request.HttpContext, "Nahrání", [name], path);
            using Servers.Work work = servers.Use(L.F($"Nahrávám „{name}“"), ct, target.FileSystem);
            try
            {
                await Uploads.WriteAsync(target, name, mode, time?.UtcDateTime, request.Body, work.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ExplorerException(L.T("Server byl odpojený."));
            }
            return Results.NoContent();
        });

        api.MapPost("/compare", (CompareRequest request, Places places, Comparisons comparisons) =>
        {
            CompareOptions options = new()
            {
                Recursive = request.Recursive, ByContent = request.ByContent, IgnoreTime = request.IgnoreTime, IncludeHidden = request.Hidden,
                Only = request.Only is { Length: > 0 } only ? only.ToHashSet() : null
            };
            Location left = places.Parse(request.Left);
            Location right = places.Parse(request.Right);
            return new
            {
                id = comparisons.Start(left, right, options),
                leftBin = RecycleBin.IsAvailable(left), rightBin = RecycleBin.IsAvailable(right),
                leftWrite = left.FileSystem.CanWrite, rightWrite = right.FileSystem.CanWrite
            };
        });
        api.MapGet("/compare/{id:int}", (int id, Comparisons comparisons, CancellationToken ct) => comparisons.GetAsync(id, ct));
        api.MapPost("/compare/{id:int}/close", (int id, Comparisons comparisons) => comparisons.Close(id));
        api.MapPost("/compare/{id:int}/run", async (int id, SyncRequest request, Comparisons comparisons, Jobs jobs, HttpContext context) =>
        {
            (Location left, Location right) = comparisons.Sides(id);
            Log(context, "Synchronizace", [Places.Format(left.FileSystem, left.Path)], Places.Format(right.FileSystem, right.Path));
            return new { id = await comparisons.RunAsync(id, request, jobs) };
        });
        api.MapGet("/compare/{id:int}/diff/{index:int}", (int id, int index, bool? space, Comparisons comparisons, CancellationToken ct) => comparisons.DiffAsync(id, index, space == true, ct));
        api.MapGet("/diff", async (string left, string right, bool? space, Places places, CancellationToken ct) =>
        {
            (Location leftFolder, IReadOnlyList<FileEntry> l) = await places.FindAsync([left], ct);
            (Location rightFolder, IReadOnlyList<FileEntry> r) = await places.FindAsync([right], ct);
            return await Comparisons.DiffAsync(leftFolder.FileSystem, l[0], rightFolder.FileSystem, r[0], space == true, ct);
        });

        api.MapGet("/texts", () => new { language = L.Language, culture = L.Culture.Name, texts = L.Load(L.Language) });
        api.MapGet("/jobs", (Jobs jobs) => jobs.All());
        api.MapPost("/jobs/{id:int}/answer", (int id, AnswerRequest answer, Jobs jobs) =>
            Enum.IsDefined(answer.Choice) && jobs.Answer(id, answer.Question, new ConflictDecision(answer.Choice, answer.All)) ? Results.NoContent() : Results.NotFound());
        api.MapPost("/jobs/{id:int}/close", (int id, Jobs jobs) => jobs.Close(id));
    }

    private static void MapSidebar(RouteGroupBuilder api, Action<HttpContext, string, IEnumerable<string>, string?> log)
    {
        api.MapGet("/sidebar", (Sidebar sidebar, Servers servers) => View(sidebar, servers));
        api.MapPost("/sidebar/pin", (PinRequest request, Sidebar sidebar, Servers servers, Places places) =>
        {
            string path = request.Path ?? "";
            if (request.Pinned)
            {
                Location folder = places.Parse(path);
                path = Places.Format(folder.FileSystem, folder.Path);
            }
            sidebar.Pin(path, request.Section, request.Pinned);
            return View(sidebar, servers);
        });
        api.MapPost("/sidebar/section", (SectionRequest request, Sidebar sidebar, Servers servers) =>
        {
            sidebar.SaveSection(request);
            return View(sidebar, servers);
        });
        api.MapPost("/sidebar/section/remove", (SectionRequest request, Sidebar sidebar, Servers servers) =>
        {
            sidebar.RemoveSection(request.Name);
            return View(sidebar, servers);
        });
        api.MapPost("/server", (ServerRequest request, Sidebar sidebar, Servers servers, HttpContext context) =>
        {
            sidebar.SaveServer(request);
            log(context, "Uložení serveru", [request.Name ?? ""], request.Address);
            servers.Forget(request.Original);
            return View(sidebar, servers);
        });
        api.MapPost("/server/remove", async (ServerRequest request, Sidebar sidebar, Servers servers, HttpContext context, CancellationToken ct) =>
        {
            sidebar.RemoveServer(request.Name);
            log(context, "Odebrání serveru", [request.Name ?? ""], null);
            await servers.DisconnectAsync(new DisconnectRequest(request.Name, true), ct);
            return View(sidebar, servers);
        });
        api.MapPost("/server/connect", (ConnectRequest request, Servers servers, CancellationToken ct) => servers.ConnectAsync(request, ct));
        api.MapPost("/server/disconnect", (DisconnectRequest request, Servers servers, CancellationToken ct) => servers.DisconnectAsync(request, ct));
    }

    private static async Task<OperationResult> DeleteAsync(IFileSystem fs, IReadOnlyList<FileEntry> entries, bool permanent, CancellationToken ct)
    {
        if (!permanent)
        {
            await RecycleBin.SendAsync([.. entries.Select(e => e.Path)]);
            return new OperationResult(entries.Count, 0, []);
        }
        List<OperationError> errors = [];
        await using IWriteBatch batch = await fs.BeginBatchAsync(ct);
        foreach (FileEntry entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await fs.DeleteAsync(entry, ct);
            }
            catch (Exception ex) when (CopyEngine.IsExpected(ex, ct))
            {
                errors.Add(new OperationError(entry.Path, ex.Message));
            }
        }
        await batch.CommitAsync(ct);
        return new OperationResult(entries.Count - errors.Count, 0, errors);
    }

    private static string What(IReadOnlyList<FileEntry> entries) => entries.Count == 1 ? $"„{entries[0].Name}“" : L.F($"vybrané položky ({entries.Count})");

    internal static void RequireWritable(Location location)
    {
        if (!location.FileSystem.CanWrite)
        {
            throw new ExplorerException(location.FileSystem.ArchivePath == null ? L.F($"{location.FileSystem.DisplayName} je jen pro čtení.") : L.T("Do tohoto archivu zapisovat nejde."));
        }
    }

    private static string NewName(Location folder, string? name)
    {
        RequireWritable(folder);
        name = (name ?? "").Trim();
        CopyEngine.CheckName(folder.FileSystem, name);
        return name;
    }

    private static async Task RequireFreeAsync(Location item, CancellationToken ct)
    {
        if (await item.FileSystem.FindAsync(item.Path, ct) != null)
        {
            throw new ExplorerException(L.T("Položka s tímto jménem už existuje."));
        }
    }
}
