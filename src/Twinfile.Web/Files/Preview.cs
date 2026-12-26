using System.Text;
using Twinfile.Core.Viewing;

namespace Twinfile.Web.Files;

public sealed record Preview(string Text, bool IsBinary, long From, long Next, string Encoding)
{
    public const int PageBytes = 128 * 1024;

    private const int HexBytes = 4 * 1024;

    static Preview() => System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Část souboru od daného místa. Čte se jen ta část, takže nezáleží na velikosti souboru.</summary>
    public static async Task<Preview> ReadAsync(Stream stream, long from, CancellationToken ct)
    {
        from = Math.Clamp(from, 0, stream.Length);
        stream.Position = from;
        byte[] buffer = new byte[(int)Math.Min(PageBytes, stream.Length - from)];
        int count = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        Memory<byte> data = buffer.AsMemory(0, count);

        byte[] start = new byte[2];
        stream.Position = 0;
        int startCount = await stream.ReadAtLeastAsync(start, 2, throwOnEndOfStream: false, ct);
        Encoding? wide = startCount < 2 ? null : (start[0], start[1]) switch
        {
            (0xFF, 0xFE) => System.Text.Encoding.Unicode,
            (0xFE, 0xFF) => System.Text.Encoding.BigEndianUnicode,
            _ => null
        };
        if (wide != null)
        {
            int even = count == stream.Length - from ? count : count & ~1;
            return new Preview(wide.GetString(data.Span[..even]).TrimStart('\uFEFF'), false, from, from + even, "UTF-16");
        }
        if (data.Span.Contains((byte)0))
        {
            int length = Math.Min(count, HexBytes);
            StringBuilder hex = new();
            for (int i = 0; i < length; i += 16)
            {
                hex.Append(LargeFile.HexRow(from + i, data.Span[i..Math.Min(i + 16, length)])).Append('\n');
            }
            return new Preview(hex.ToString(), true, from, from + length, "hex");
        }

        // Stránka má končit celým řádkem, jinak by se mohl rozdělit znak.
        if (from + count < stream.Length && data.Span.LastIndexOf((byte)'\n') is >= 0 and var newLine)
        {
            data = data[..(newLine + 1)];
        }
        long next = from + data.Length;
        try
        {
            int complete = next < stream.Length ? CompleteUtf8(data.Span) : data.Length;
            string text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data.Span[..complete]);
            return new Preview(text.TrimStart('\uFEFF'), false, from, from + complete, "UTF-8");
        }
        catch (DecoderFallbackException)
        {
            return new Preview(System.Text.Encoding.GetEncoding(1250).GetString(data.Span), false, from, next, "Windows-1250");
        }
    }

    private static int CompleteUtf8(ReadOnlySpan<byte> data)
    {
        for (int back = 1; back <= Math.Min(3, data.Length); back++)
        {
            byte b = data[^back];
            if ((b & 0xC0) == 0xC0)
            {
                int length = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : 2;
                return length > back ? data.Length - back : data.Length;
            }
            if ((b & 0x80) == 0)
            {
                break;
            }
        }
        return data.Length;
    }

    /// <summary>Obrázky, které prohlížeč zobrazí a nemůžou obsahovat skript (proto ne SVG).</summary>
    public static string? ImageType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".bmp" => "image/bmp",
        _ => null
    };
}
