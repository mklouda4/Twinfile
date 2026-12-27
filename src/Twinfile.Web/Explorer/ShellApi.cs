using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;

namespace Twinfile.Web.Explorer;

/// <param name="Window">Spustit ve vlastním okně na ploše, hodí se pro programy, které se na něco ptají.</param>
public sealed record ShellRequest(string? Path, string? Command, ShellKind? Kind, bool Window);

/// <summary>
/// Příkazová řádka pod panely. Výstup teče v odpovědi, takže s ní příkaz žije a umírá: po zavření stránky ani po
/// ukončení webu nezůstane na pozadí nic, co by nebylo vidět a nešlo zastavit.
/// </summary>
public static class ShellApi
{
    /// <summary>Víc řádků na odeslání nečeká, příkaz se místo toho přibrzdí.</summary>
    private const int Waiting = 20_000;

    private const int LongestLine = 10_000;

    private enum Output
    {
        Text,
        Error,
        Result
    }

    /// <summary>
    /// Spuštěné programy dědí proměnné prostředí. Klíč k webu nemá dostat žádný z nich a s adresou a režimem webu by se
    /// jiná aplikace pokusila poslouchat na stejném portu.
    /// </summary>
    public static void ForgetOwnEnvironment()
    {
        foreach (string name in new[] { "LocalKey", "LocalHost", "LocalOnly", "ASPNETCORE_ENVIRONMENT", "ASPNETCORE_URLS" })
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    public static void MapShell(this RouteGroupBuilder api)
    {
        api.MapPost("/shell", (ShellRequest request, Places places, IHostApplicationLifetime lifetime, HttpContext context) =>
        {
            Location folder = places.Parse(request.Path);
            if (folder.FileSystem is not LocalFileSystem || !Directory.Exists(folder.Path))
            {
                throw new ExplorerException(L.T("Příkazy jdou spouštět jen ve složce na disku"));
            }
            string command = (request.Command ?? "").Trim();
            ShellKind kind = request.Kind is { } wanted && Shell.Available.Contains(wanted) ? wanted : Shell.Available[0];
            if (command == "")
            {
                return Results.NoContent();
            }
            // Samotné „powershell“ chce terminál, a ten web nemá.
            ShellKind? terminal = Shell.AsShell(command);
            if (terminal != null || request.Window)
            {
                Process.Start(Shell.BuildWindow(terminal ?? kind, terminal == null ? command : null, folder.Path))?.Dispose();
                return Results.NoContent();
            }
            if (Shell.ChangeDirectoryTarget(command, folder.Path) is { } target)
            {
                return Results.Ok(new { go = target });
            }
            ProcessStartInfo program = Shell.Build(kind, command, folder.Path);
            return Results.Stream(stream => RunAsync(program, stream, context.RequestAborted, lifetime.ApplicationStopping), "application/x-ndjson");
        });
    }

    /// <summary>Každý řádek odpovědi je pole dvojic [druh, text].</summary>
    private static async Task RunAsync(ProcessStartInfo program, Stream stream, CancellationToken aborted, CancellationToken stopping)
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(aborted, stopping);
        CancellationToken ct = stop.Token;
        Channel<(Output Kind, string Text)> lines = Channel.CreateBounded<(Output, string)>(Waiting);
        Task run = Task.Run(async () =>
        {
            Stopwatch clock = Stopwatch.StartNew();
            try
            {
                int code = await Shell.RunAsync(program, (text, isError) => Add(isError ? Output.Error : Output.Text, text), ct);
                Add(Output.Result, L.F($"Kód {code} · {clock.Elapsed.TotalSeconds:0.0} s"));
            }
            catch (OperationCanceledException)
            {
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 2)
            {
                Add(Output.Error, L.F($"Program {Path.GetFileName(program.FileName)} na tomhle počítači není."));
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
            {
                Add(Output.Error, ex.Message);
            }
            finally
            {
                lines.Writer.TryComplete();
            }
        }, CancellationToken.None);
        try
        {
            while (await lines.Reader.WaitToReadAsync(ct))
            {
                List<object[]> batch = [];
                while (batch.Count < Waiting && lines.Reader.TryRead(out (Output Kind, string Text) line))
                {
                    batch.Add([(int)line.Kind, line.Text]);
                }
                await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(batch), ct);
                await stream.WriteAsync("\n"u8.ToArray(), ct);
                await stream.FlushAsync(ct);
                await Task.Delay(40, ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // Stránka se zavřela nebo příkaz zastavila.
        }
        finally
        {
            await stop.CancelAsync();
            await run;
        }

        void Add(Output kind, string text)
        {
            if (text.Length > LongestLine)
            {
                text = text[..LongestLine] + "…";
            }
            if (!lines.Writer.TryWrite((kind, text)))
            {
                lines.Writer.WriteAsync((kind, text), ct).AsTask().GetAwaiter().GetResult();
            }
        }
    }
}
