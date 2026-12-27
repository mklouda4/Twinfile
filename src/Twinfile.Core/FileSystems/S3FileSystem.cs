using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class S3FileSystem : IFileSystem, IAsyncDisposable
{
	private const int PartSize = 16777216;

	private const string EmptyHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

	private readonly S3Options _options;

	private readonly Uri _endpoint;

	private readonly HttpClient _http;

	public string Id => "s3:" + _endpoint?.ToString() + ":" + _options.AccessKey;

	public string DisplayName { get; }

	public bool CanWrite => true;

	public bool PreservesTimestamps => false;

	public StringComparer NameComparer => StringComparer.Ordinal;

	public string Root => "/";

	public S3FileSystem(S3Options options, string displayName)
	{
		_options = options;
		_endpoint = new Uri(options.Endpoint.TrimEnd('/') + "/");
		_http = new HttpClient(new SocketsHttpHandler
		{
			AllowAutoRedirect = false
		})
		{
			Timeout = Timeout.InfiniteTimeSpan
		};
		DisplayName = displayName;
	}

	public string Combine(string directory, string name)
	{
		return UnixPath.Combine(directory, name);
	}

	public string? GetParent(string path)
	{
		return UnixPath.GetParent(path);
	}

	private static (string Bucket, string Key) Split(string path)
	{
		string full = path.TrimStart('/');
		int slash = full.IndexOf('/');
		return slash < 0 ? (full, "") : (full[..slash], full[(slash + 1)..].TrimEnd('/'));
	}

	public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, key) = Split(path);
		if (bucket == "")
		{
			return Elements((await XmlAsync(HttpMethod.Get, "", "", [], ct)).Root, "Bucket").Select((XElement b) =>
			{
				string name = Value(b, "Name") ?? "";
				return new FileEntry(name, "/" + name, IsDirectory: true, 0L, Date(Value(b, "CreationDate")));
			}).ToList();
		}
		string prefix = ((key == "") ? "" : (key + "/"));
		List<FileEntry> result = new List<FileEntry>();
		await foreach (XElement page in PagesAsync(bucket, prefix, "/", ct))
		{
			foreach (XElement folder in Elements(page, "CommonPrefixes"))
			{
				string folderName = Value(folder, "Prefix")![prefix.Length..].TrimEnd('/');
				if (folderName != "")
				{
					result.Add(new FileEntry(folderName, Combine(path, folderName), IsDirectory: true, 0L, DateTime.UnixEpoch));
				}
			}
			foreach (XElement file in Elements(page, "Contents"))
			{
				string fileName = Value(file, "Key")![prefix.Length..];
				if (fileName != "")
				{
					result.Add(new FileEntry(fileName, Combine(path, fileName), IsDirectory: false, long.Parse(Value(file, "Size")!, CultureInfo.InvariantCulture), Date(Value(file, "LastModified"))));
				}
			}
		}
		return result;
	}

	private async IAsyncEnumerable<XElement> PagesAsync(string bucket, string prefix, string? delimiter, [EnumeratorCancellation] CancellationToken ct)
	{
		string? next = null;
		do
		{
			List<(string, string)> query = new List<(string, string)>
			{
				("list-type", "2"),
				("prefix", prefix)
			};
			if (delimiter != null)
			{
				query.Add(("delimiter", delimiter));
			}
			if (next != null)
			{
				query.Add(("continuation-token", next));
			}
			XElement root = (await XmlAsync(HttpMethod.Get, bucket, "", query, ct)).Root!;
			yield return root;
			next = Value(root, "NextContinuationToken");
			if (string.IsNullOrEmpty(next) && Value(root, "IsTruncated") == "true")
			{
				// Podle neúplného výpisu by se složka smazala nebo přesunula jen zčásti.
				throw new IOException(L.T("S3 nevrátilo celý výpis složky."));
			}
		}
		while (!string.IsNullOrEmpty(next));
	}

	public async Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, key) = Split(path);
		string name = UnixPath.GetName(path);
		if (bucket == "")
		{
			return new FileEntry("", "/", IsDirectory: true, 0L, DateTime.UnixEpoch);
		}
		if (key == "")
		{
			using (HttpResponseMessage bucketHead = await SendAsync(HttpMethod.Head, bucket, "", [], null, EmptyHash, null, ct, allowNotFound: true))
			{
				return (bucketHead.StatusCode == HttpStatusCode.NotFound) ? null : new FileEntry(name, path, IsDirectory: true, 0L, DateTime.UnixEpoch);
			}
		}
		using (HttpResponseMessage head = await SendAsync(HttpMethod.Head, bucket, key, [], null, EmptyHash, null, ct, allowNotFound: true))
		{
			if (head.StatusCode != HttpStatusCode.NotFound)
			{
				return new FileEntry(name, path, IsDirectory: false, head.Content.Headers.ContentLength.GetValueOrDefault(), head.Content.Headers.LastModified?.UtcDateTime ?? DateTime.UnixEpoch);
			}
		}
		return Elements((await XmlAsync(HttpMethod.Get, bucket, "", new List<(string, string)>(3)
		{
			("list-type", "2"),
			("prefix", key + "/"),
			("max-keys", "1")
		}, ct)).Root, "Contents").Any() ? new FileEntry(name, path, IsDirectory: true, 0L, DateTime.UnixEpoch) : null;
	}

	public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, key) = Split(path);
		HttpResponseMessage response = await SendAsync(HttpMethod.Get, bucket, key, [], null, EmptyHash, null, ct);
		return new OwningStream(await response.Content.ReadAsStreamAsync(ct), response);
	}

	public async Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, key) = Split(path);
		if (key == "")
		{
			throw new IOException(L.T("Soubor nejde uložit mimo bucket."));
		}
		byte[] buffer = new byte[PartSize];
		int read = await content.ReadAtLeastAsync(buffer, PartSize, throwOnEndOfStream: false, ct);
		if (read < PartSize)
		{
			await PutAsync(bucket, key, [], buffer.AsMemory(0, read), ct);
			return;
		}
		string uploadId = Value((await XmlAsync(HttpMethod.Post, bucket, key, [("uploads", "")], ct)).Root, "UploadId") ?? throw new IOException(L.T("S3 vrátilo chybu: ") + L.T("neznámá"));
		try
		{
			List<XElement> parts = new List<XElement>();
			while (read > 0)
			{
				int number = parts.Count + 1;
				if (number > 10000)
				{
					throw new IOException(L.T("Soubor je pro nahrání po částech moc velký (limit 160 GB)."));
				}
				string tag = await PutAsync(bucket, key, new List<(string, string)>(2)
				{
					("partNumber", number.ToString(CultureInfo.InvariantCulture)),
					("uploadId", uploadId)
				}, buffer.AsMemory(0, read), ct);
				parts.Add(new XElement("Part", new XElement("PartNumber", number), new XElement("ETag", tag)));
				read = await content.ReadAtLeastAsync(buffer, PartSize, throwOnEndOfStream: false, ct);
			}
			byte[] bytes = Encoding.UTF8.GetBytes(new XElement("CompleteMultipartUpload", parts).ToString());
			using HttpResponseMessage done = await SendAsync(HttpMethod.Post, bucket, key, [("uploadId", uploadId)], new ByteArrayContent(bytes), Hex(SHA256.HashData(bytes)), null, ct);
			await ThrowIfErrorBodyAsync(done, ct);
		}
		catch
		{
			try
			{
				using (await SendAsync(HttpMethod.Delete, bucket, key, [("uploadId", uploadId)], null, EmptyHash, null, CancellationToken.None))
				{
				}
			}
			catch (Exception ignored) when (ignored is IOException or HttpRequestException)
			{
			}
			throw;
		}
	}

	private async Task<string> PutAsync(string bucket, string key, List<(string, string)> query, ReadOnlyMemory<byte> data, CancellationToken ct)
	{
		using HttpResponseMessage response = await SendAsync(HttpMethod.Put, bucket, key, query, new ReadOnlyMemoryContent(data), Hex(SHA256.HashData(data.Span)), null, ct);
		return response.Headers.ETag?.ToString() ?? "";
	}

	public async Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, key) = Split(path);
		if (key != "")
		{
			await PutAsync(bucket, key + "/", [], ReadOnlyMemory<byte>.Empty, ct);
		}
		else if ((await FindAsync(path, ct)) is null)
		{
			await PutAsync(bucket, "", [], ReadOnlyMemory<byte>.Empty, ct);
		}
	}

	private async Task<List<string>> KeysAsync(string bucket, FileEntry entry, string key, CancellationToken ct)
	{
		if (!entry.IsDirectory)
		{
			return [key];
		}
		List<string> keys = new List<string>();
		await foreach (XElement page in PagesAsync(bucket, key + "/", null, ct))
		{
			keys.AddRange(from o in Elements(page, "Contents")
				select Value(o, "Key")!);
		}
		return keys;
	}

	public async Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, key) = Split(entry.Path);
		if (key == "")
		{
			using (await SendAsync(HttpMethod.Delete, bucket, "", [], null, EmptyHash, null, ct))
			{
				return;
			}
		}
		foreach (string stored in await KeysAsync(bucket, entry, key, ct))
		{
			(await SendAsync(HttpMethod.Delete, bucket, stored, [], null, EmptyHash, null, ct)).Dispose();
		}
	}

	public async Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, key) = Split(entry.Path);
		var (newBucket, newKey) = Split(newPath);
		if (key == "" || newKey == "")
		{
			throw new NotSupportedException(L.T("Bucket nejde přejmenovat."));
		}
		if ((await FindAsync(newPath, ct)) is not null)
		{
			throw new IOException(L.F($"{newPath} už existuje."));
		}
		List<string> keys = await KeysAsync(bucket, entry, key, ct);
		foreach (string stored in keys)
		{
			using HttpResponseMessage response = await SendAsync(HttpMethod.Put, newBucket, newKey + stored[key.Length..], [], null, EmptyHash, "/" + Encode(bucket) + "/" + EncodePath(stored), ct);
			await ThrowIfErrorBodyAsync(response, ct);
		}
		foreach (string old in keys)
		{
			(await SendAsync(HttpMethod.Delete, bucket, old, [], null, EmptyHash, null, ct)).Dispose();
		}
	}

	private async Task<XDocument> XmlAsync(HttpMethod method, string bucket, string key, List<(string, string)> query, CancellationToken ct)
	{
		using HttpResponseMessage response = await SendAsync(method, bucket, key, query, null, EmptyHash, null, ct);
		return await XDocument.LoadAsync(await response.Content.ReadAsStreamAsync(ct), LoadOptions.None, ct);
	}

	private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string bucket, string key, List<(string Name, string Value)> query, HttpContent? content, string payloadHash, string? copySource, CancellationToken ct, bool allowNotFound = false)
	{
		string path = _endpoint.AbsolutePath + ((bucket == "") ? "" : (Encode(bucket) + ((key == "") ? "" : ("/" + EncodePath(key)))));
		string queryText = string.Join('&', from q in query.Select(((string Name, string Value) q) => (Name: Encode(q.Name), Value: Encode(q.Value))).OrderBy(((string Name, string Value) q) => q.Name, StringComparer.Ordinal)
			select q.Name + "=" + q.Value);
		Uri uri = new Uri(_endpoint.GetLeftPart(UriPartial.Authority) + path + ((queryText == "") ? "" : ("?" + queryText)), new UriCreationOptions
		{
			DangerousDisablePathAndQueryCanonicalization = true
		});
		string time = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
		SortedDictionary<string, string> headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
		{
			["host"] = uri.Authority,
			["x-amz-content-sha256"] = payloadHash,
			["x-amz-date"] = time
		};
		if (copySource != null)
		{
			headers["x-amz-copy-source"] = copySource;
		}
		string signedHeaders = string.Join(';', headers.Keys);
		string canonicalRequest = string.Join('\n', method.Method, path, queryText, string.Concat(headers.Select(h => h.Key + ":" + h.Value + "\n")), signedHeaders, payloadHash);
		string scope = time[..8] + "/" + _options.Region + "/s3/aws4_request";
		string toSign = $"AWS4-HMAC-SHA256\n{time}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)))}";
		byte[] signingKey = Encoding.UTF8.GetBytes("AWS4" + _options.SecretKey);
		foreach (string step in new[] { time[..8], _options.Region, "s3", "aws4_request" })
		{
			signingKey = Hmac(signingKey, step);
		}
		using HttpRequestMessage request = new HttpRequestMessage(method, uri)
		{
			Content = content
		};
		if (content == null && (method == HttpMethod.Put || method == HttpMethod.Post))
		{
			request.Content = new ByteArrayContent(Array.Empty<byte>());
		}
		foreach (KeyValuePair<string, string> header in headers.Where((KeyValuePair<string, string> h) => h.Key != "host"))
		{
			request.Headers.TryAddWithoutValidation(header.Key, header.Value);
		}
		request.Headers.Authorization = new AuthenticationHeaderValue("AWS4-HMAC-SHA256", $"Credential={_options.AccessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={Hex(Hmac(signingKey, toSign))}");
		HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
		if (response.IsSuccessStatusCode || (allowNotFound && response.StatusCode == HttpStatusCode.NotFound))
		{
			return response;
		}
		using (response)
		{
			string body = await response.Content.ReadAsStringAsync(ct);
			throw new IOException(L.F($"S3 vrátilo {(int)response.StatusCode}: {ErrorText(body) ?? response.ReasonPhrase}"));
		}
	}

	private static async Task ThrowIfErrorBodyAsync(HttpResponseMessage response, CancellationToken ct)
	{
		string body = await response.Content.ReadAsStringAsync(ct);
		if (body.Contains("<Error>", StringComparison.Ordinal))
		{
			throw new IOException(L.T("S3 vrátilo chybu: ") + (ErrorText(body) ?? L.T("neznámá")));
		}
	}

	private static string? ErrorText(string body)
	{
		try
		{
			XElement? root = XDocument.Parse(body).Root;
			return (Value(root, "Code") + " " + Value(root, "Message")).Trim();
		}
		catch (XmlException)
		{
			return null;
		}
	}

	private static IEnumerable<XElement> Elements(XElement? root, string name)
	{
		return from e in (root?.Descendants() ?? [])
			where e.Name.LocalName == name
			select e;
	}

	private static string? Value(XElement? parent, string name)
	{
		return parent?.Elements().FirstOrDefault((XElement e) => e.Name.LocalName == name)?.Value;
	}

	private static DateTime Date(string? text)
	{
		if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var result))
		{
			return DateTime.UnixEpoch;
		}
		return result.UtcDateTime;
	}

	private static string Encode(string value)
	{
		return Uri.EscapeDataString(value);
	}

	private static string EncodePath(string key)
	{
		return string.Join('/', key.Split('/').Select(Encode));
	}

	private static string Hex(byte[] data)
	{
		return Convert.ToHexStringLower(data);
	}

	private static byte[] Hmac(byte[] key, string data)
	{
		return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
	}

	public ValueTask DisposeAsync()
	{
		_http.Dispose();
		return ValueTask.CompletedTask;
	}
}
