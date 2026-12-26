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
		string text = path.TrimStart('/');
		int num = text.IndexOf('/');
		if (num >= 0)
		{
			string item = text.Substring(0, num);
			string text2 = text;
			int num2 = num + 1;
			return (Bucket: item, Key: text2.Substring(num2, text2.Length - num2).TrimEnd('/'));
		}
		return (Bucket: text, Key: "");
	}

	public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		var (text, text2) = Split(path);
		if (text == "")
		{
			return Elements((await XmlAsync(HttpMethod.Get, "", "", new List<(string, string)>(), ct)).Root, "Bucket").Select((XElement b) =>
			{
				string text6 = Value(b, "Name");
				return new FileEntry(text6, "/" + text6, IsDirectory: true, 0L, Date(Value(b, "CreationDate")));
			}).ToList();
		}
		string prefix = ((text2 == "") ? "" : (text2 + "/"));
		List<FileEntry> result = new List<FileEntry>();
		await foreach (XElement item in PagesAsync(text, prefix, "/", ct))
		{
			foreach (XElement item2 in Elements(item, "CommonPrefixes"))
			{
				string text3 = Value(item2, "Prefix");
				int length = prefix.Length;
				string text4 = text3.Substring(length, text3.Length - length).TrimEnd('/');
				if (text4 != "")
				{
					result.Add(new FileEntry(text4, Combine(path, text4), IsDirectory: true, 0L, DateTime.UnixEpoch));
				}
			}
			foreach (XElement item3 in Elements(item, "Contents"))
			{
				string text3 = Value(item3, "Key");
				int length = prefix.Length;
				string text5 = text3.Substring(length, text3.Length - length);
				if (text5 != "")
				{
					result.Add(new FileEntry(text5, Combine(path, text5), IsDirectory: false, long.Parse(Value(item3, "Size"), CultureInfo.InvariantCulture), Date(Value(item3, "LastModified"))));
				}
			}
		}
		return result;
	}

	private async IAsyncEnumerable<XElement> PagesAsync(string bucket, string prefix, string? delimiter, [EnumeratorCancellation] CancellationToken ct)
	{
		string text = null;
		do
		{
			List<(string, string)> list = new List<(string, string)>
			{
				("list-type", "2"),
				("prefix", prefix)
			};
			if (delimiter != null)
			{
				list.Add(("delimiter", delimiter));
			}
			if (text != null)
			{
				list.Add(("continuation-token", text));
			}
			XElement root = (await XmlAsync(HttpMethod.Get, bucket, "", list, ct)).Root;
			yield return root;
			text = Value(root, "NextContinuationToken");
		}
		while (!string.IsNullOrEmpty(text));
	}

	public async Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		(string, string) tuple = Split(path);
		string bucket = tuple.Item1;
		string key = tuple.Item2;
		string name = UnixPath.GetName(path);
		if (bucket == "")
		{
			return new FileEntry("", "/", IsDirectory: true, 0L, DateTime.UnixEpoch);
		}
		if (key == "")
		{
			using (HttpResponseMessage httpResponseMessage = await SendAsync(HttpMethod.Head, bucket, "", new List<(string, string)>(), null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", null, ct, allowNotFound: true))
			{
				return (httpResponseMessage.StatusCode == HttpStatusCode.NotFound) ? null : new FileEntry(name, path, IsDirectory: true, 0L, DateTime.UnixEpoch);
			}
		}
		using (HttpResponseMessage httpResponseMessage2 = await SendAsync(HttpMethod.Head, bucket, key, new List<(string, string)>(), null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", null, ct, allowNotFound: true))
		{
			if (httpResponseMessage2.StatusCode != HttpStatusCode.NotFound)
			{
				return new FileEntry(name, path, IsDirectory: false, httpResponseMessage2.Content.Headers.ContentLength.GetValueOrDefault(), httpResponseMessage2.Content.Headers.LastModified?.UtcDateTime ?? DateTime.UnixEpoch);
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
		(string Bucket, string Key) tuple = Split(path);
		string item = tuple.Bucket;
		string item2 = tuple.Key;
		HttpResponseMessage response = await SendAsync(HttpMethod.Get, item, item2, new List<(string, string)>(), null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", null, ct);
		return new OwningStream(await response.Content.ReadAsStreamAsync(ct), response);
	}

	public async Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, key) = Split(path);
		if (key == "")
		{
			throw new IOException(L.T("Soubor nejde uložit mimo bucket."));
		}
		byte[] buffer = new byte[16777216];
		int read = await content.ReadAtLeastAsync(buffer, 16777216, throwOnEndOfStream: false, ct);
		if (read < 16777216)
		{
			await PutAsync(bucket, key, new List<(string, string)>(), buffer.AsMemory(0, read), ct);
			return;
		}
		string uploadId = Value((await XmlAsync(HttpMethod.Post, bucket, key, new List<(string, string)>(1) { ("uploads", "") }, ct)).Root, "UploadId");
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
				string content2 = await PutAsync(bucket, key, new List<(string, string)>(2)
				{
					("partNumber", number.ToString(CultureInfo.InvariantCulture)),
					("uploadId", uploadId)
				}, buffer.AsMemory(0, read), ct);
				parts.Add(new XElement("Part", new XElement("PartNumber", number), new XElement("ETag", content2)));
				read = await content.ReadAtLeastAsync(buffer, 16777216, throwOnEndOfStream: false, ct);
			}
			byte[] bytes = Encoding.UTF8.GetBytes(new XElement("CompleteMultipartUpload", parts).ToString());
			using HttpResponseMessage done = await SendAsync(HttpMethod.Post, bucket, key, new List<(string, string)>(1) { ("uploadId", uploadId) }, new ByteArrayContent(bytes), Hex(SHA256.HashData(bytes)), null, ct);
			await ThrowIfErrorBodyAsync(done, ct);
		}
		catch
		{
			try
			{
				using (await SendAsync(HttpMethod.Delete, bucket, key, new List<(string, string)>(1) { ("uploadId", uploadId) }, null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", null, CancellationToken.None))
				{
				}
			}
			catch (Exception ex) when ((ex is IOException || ex is HttpRequestException) ? true : false)
			{
			}
			throw;
		}
	}

	private async Task<string> PutAsync(string bucket, string key, List<(string, string)> query, ReadOnlyMemory<byte> data, CancellationToken ct)
	{
		using HttpResponseMessage httpResponseMessage = await SendAsync(HttpMethod.Put, bucket, key, query, new ReadOnlyMemoryContent(data), Hex(SHA256.HashData(data.Span)), null, ct);
		return httpResponseMessage.Headers.ETag?.ToString() ?? "";
	}

	public async Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, text) = Split(path);
		if (text != "")
		{
			await PutAsync(bucket, text + "/", new List<(string, string)>(), ReadOnlyMemory<byte>.Empty, ct);
		}
		else if ((object)(await FindAsync(path, ct)) == null)
		{
			await PutAsync(bucket, "", new List<(string, string)>(), ReadOnlyMemory<byte>.Empty, ct);
		}
	}

	private async Task<List<string>> KeysAsync(string bucket, FileEntry entry, string key, CancellationToken ct)
	{
		if (!entry.IsDirectory)
		{
			return new List<string>(1) { key };
		}
		List<string> keys = new List<string>();
		await foreach (XElement item in PagesAsync(bucket, key + "/", null, ct))
		{
			keys.AddRange(from o in Elements(item, "Contents")
				select Value(o, "Key"));
		}
		return keys;
	}

	public async Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken))
	{
		var (bucket, text) = Split(entry.Path);
		if (text == "")
		{
			using (await SendAsync(HttpMethod.Delete, bucket, "", new List<(string, string)>(), null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", null, ct))
			{
				return;
			}
		}
		foreach (string item in await KeysAsync(bucket, entry, text, ct))
		{
			(await SendAsync(HttpMethod.Delete, bucket, item, new List<(string, string)>(), null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", null, ct)).Dispose();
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
		if ((object)(await FindAsync(newPath, ct)) != null)
		{
			throw new IOException(L.F($"{newPath} už existuje."));
		}
		List<string> keys = await KeysAsync(bucket, entry, key, ct);
		foreach (string item in keys)
		{
			S3FileSystem s3FileSystem = this;
			HttpMethod put = HttpMethod.Put;
			string text = item;
			int length = key.Length;
			using HttpResponseMessage response = await s3FileSystem.SendAsync(put, newBucket, newKey + text.Substring(length, text.Length - length), new List<(string, string)>(), null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", "/" + Encode(bucket) + "/" + EncodePath(item), ct);
			await ThrowIfErrorBodyAsync(response, ct);
		}
		foreach (string item2 in keys)
		{
			(await SendAsync(HttpMethod.Delete, bucket, item2, new List<(string, string)>(), null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", null, ct)).Dispose();
		}
	}

	private async Task<XDocument> XmlAsync(HttpMethod method, string bucket, string key, List<(string, string)> query, CancellationToken ct)
	{
		using HttpResponseMessage response = await SendAsync(method, bucket, key, query, null, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", null, ct);
		return await XDocument.LoadAsync(await response.Content.ReadAsStreamAsync(ct), LoadOptions.None, ct);
	}

	private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string bucket, string key, List<(string Name, string Value)> query, HttpContent? content, string payloadHash, string? copySource, CancellationToken ct, bool allowNotFound = false)
	{
		string text = _endpoint.AbsolutePath + ((bucket == "") ? "" : (Encode(bucket) + ((key == "") ? "" : ("/" + EncodePath(key)))));
		string text2 = string.Join('&', from q in query.Select(((string Name, string Value) q) => (Name: Encode(q.Name), Value: Encode(q.Value))).OrderBy(((string Name, string Value) q) => q.Name, StringComparer.Ordinal)
			select q.Name + "=" + q.Value);
		Uri uri = new Uri(_endpoint.GetLeftPart(UriPartial.Authority) + text + ((text2 == "") ? "" : ("?" + text2)), new UriCreationOptions
		{
			DangerousDisablePathAndQueryCanonicalization = true
		});
		string text3 = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
		SortedDictionary<string, string> sortedDictionary = new SortedDictionary<string, string>(StringComparer.Ordinal)
		{
			["host"] = uri.Authority,
			["x-amz-content-sha256"] = payloadHash,
			["x-amz-date"] = text3
		};
		if (copySource != null)
		{
			sortedDictionary["x-amz-copy-source"] = copySource;
		}
		string text4 = string.Join(';', sortedDictionary.Keys);
		string[] buffer = new string[6];
		buffer[0] = method.Method;
		buffer[1] = text;
		buffer[2] = text2;
		buffer[3] = string.Concat(sortedDictionary.Select((KeyValuePair<string, string> h) => h.Key + ":" + h.Value + "\n"));
		buffer[4] = text4;
		buffer[5] = payloadHash;
		string s = string.Join('\n', buffer);
		string value = text3.Substring(0, 8) + "/" + _options.Region + "/s3/aws4_request";
		string data = $"AWS4-HMAC-SHA256\n{text3}\n{value}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(s)))}";
		byte[] key2 = Encoding.UTF8.GetBytes("AWS4" + _options.SecretKey);
		string[] array = new string[4]
		{
			text3.Substring(0, 8),
			_options.Region,
			"s3",
			"aws4_request"
		};
		foreach (string data2 in array)
		{
			key2 = Hmac(key2, data2);
		}
		using HttpRequestMessage request = new HttpRequestMessage(method, uri)
		{
			Content = content
		};
		if (content == null && (method == HttpMethod.Put || method == HttpMethod.Post))
		{
			request.Content = new ByteArrayContent(Array.Empty<byte>());
		}
		foreach (KeyValuePair<string, string> item in sortedDictionary.Where((KeyValuePair<string, string> h) => h.Key != "host"))
		{
			request.Headers.TryAddWithoutValidation(item.Key, item.Value);
		}
		request.Headers.Authorization = new AuthenticationHeaderValue("AWS4-HMAC-SHA256", $"Credential={_options.AccessKey}/{value}, SignedHeaders={text4}, Signature={Hex(Hmac(key2, data))}");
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
		string text = await response.Content.ReadAsStringAsync(ct);
		if (text.Contains("<Error>", StringComparison.Ordinal))
		{
			throw new IOException(L.T("S3 vrátilo chybu: ") + (ErrorText(text) ?? L.T("neznámá")));
		}
	}

	private static string? ErrorText(string body)
	{
		try
		{
			XElement root = XDocument.Parse(body).Root;
			return (Value(root, "Code") + " " + Value(root, "Message")).Trim();
		}
		catch (XmlException)
		{
			return null;
		}
	}

	private static IEnumerable<XElement> Elements(XElement root, string name)
	{
		return from e in root.Descendants()
			where e.Name.LocalName == name
			select e;
	}

	private static string? Value(XElement parent, string name)
	{
		return parent.Elements().FirstOrDefault((XElement e) => e.Name.LocalName == name)?.Value;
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
