using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace Twinfile.Web.Tests;

/// <summary>Nejmenší server S3 v paměti: výpis po stránkách, čtení, zápis, kopírování a mazání. Podpis nekontroluje.</summary>
internal sealed class FakeS3 : IDisposable
{
    private readonly HttpListener _listener = new();

    /// <summary>Klíčem je „bucket/cesta“.</summary>
    public ConcurrentDictionary<string, byte[]> Files { get; } = new();

    /// <summary>Skutečný server vrací 1000 položek, tady stačí málo, aby každý výpis složky šel po stránkách.</summary>
    public int PageSize { get; init; } = 2;

    /// <summary>Server, který další stránku neohlásí značkou.</summary>
    public bool ForgetsToken { get; init; }

    public string Address { get; }

    public FakeS3()
    {
        TcpListener free = new(IPAddress.Loopback, 0);
        free.Start();
        Address = $"http://localhost:{((IPEndPoint)free.LocalEndpoint).Port}";
        free.Stop();
        _listener.Prefixes.Add(Address + "/");
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                try
                {
                    await AnswerAsync(await _listener.GetContextAsync());
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
            }
        });
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        string path = Uri.UnescapeDataString(context.Request.Url!.AbsolutePath).Trim('/');
        using HttpListenerResponse response = context.Response;
        if (context.Request.HttpMethod == "PUT")
        {
            if (context.Request.Headers["x-amz-copy-source"] is { } source)
            {
                Files[path] = Files[Uri.UnescapeDataString(source).Trim('/')];
                await XmlAsync(response, new XElement("CopyObjectResult"));
                return;
            }
            MemoryStream content = new();
            await context.Request.InputStream.CopyToAsync(content);
            Files[path] = content.ToArray();
            response.Headers["ETag"] = "\"1\"";
        }
        else if (context.Request.HttpMethod == "DELETE")
        {
            Files.TryRemove(path, out _);
            response.StatusCode = 204;
        }
        else if (path == "")
        {
            await XmlAsync(response, new XElement("ListAllMyBucketsResult", new XElement("Buckets", Files.Keys.Select(k => k.Split('/')[0]).Distinct()
                .Select(b => new XElement("Bucket", new XElement("Name", b), new XElement("CreationDate", "2024-05-06T07:08:09Z"))))));
        }
        else if (!path.Contains('/') && context.Request.HttpMethod == "GET")
        {
            string start = path + "/" + context.Request.QueryString["prefix"];
            string[] found = [.. Files.Keys.Where(k => k.StartsWith(start, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
            bool folders = context.Request.QueryString["delimiter"] == "/";
            XElement[] all =
            [
                .. found.Where(k => !folders || !k[start.Length..].Contains('/')).Select(k => new XElement("Contents", new XElement("Key", k[(path.Length + 1)..]), new XElement("Size", Files[k].Length), new XElement("LastModified", "2024-05-06T07:08:09Z"))),
                .. found.Where(k => folders && k[start.Length..].Contains('/')).Select(k => k[(path.Length + 1)..(k.IndexOf('/', start.Length) + 1)]).Distinct().Select(p => new XElement("CommonPrefixes", new XElement("Prefix", p)))
            ];
            int from = int.Parse(context.Request.QueryString["continuation-token"] ?? "0");
            int to = from + PageSize;
            bool more = to < all.Length;
            // Značku další stránky zná jen druhá verze výpisu.
            bool token = more && !ForgetsToken && context.Request.QueryString["list-type"] == "2";
            await XmlAsync(response, new XElement("ListBucketResult", new XElement("IsTruncated", more ? "true" : "false"),
                token ? new XElement("NextContinuationToken", to) : null, all.Skip(from).Take(PageSize)));
        }
        else if (Files.TryGetValue(path, out byte[]? content))
        {
            response.ContentLength64 = content.Length;
            response.Headers["Last-Modified"] = "Mon, 06 May 2024 07:08:09 GMT";
            if (context.Request.HttpMethod == "GET")
            {
                await response.OutputStream.WriteAsync(content);
            }
        }
        else
        {
            response.StatusCode = 404;
        }
    }

    private static async Task XmlAsync(HttpListenerResponse response, XElement content)
    {
        response.ContentType = "application/xml";
        await response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(content.ToString()));
    }

    public void Dispose() => _listener.Close();
}
