using System.Globalization;

namespace Twinfile.Web.Files;

/// <summary>Adresy a zápis hodnot. Cesta je v dotazu, takže na jméně souboru nezáleží (%, #, ?).</summary>
public static class Links
{
    private static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");

    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");

    public static string Browse(string folder, string path = "") => To("browse", folder, path);

    public static string View(string folder, string path, long from = 0) => To("view", folder, path) + (from > 0 ? $"&from={from}" : "");

    public static string Download(string folder, string path) => To("download", folder, path);

    public static string Image(string folder, string path) => To("image", folder, path);

    public static string Compare(string left, string right = "") =>
        $"compare?left={Uri.EscapeDataString(left)}" + (right == "" ? "" : $"&right={Uri.EscapeDataString(right)}");

    private static string To(string page, string folder, string path) =>
        $"{page}?folder={Uri.EscapeDataString(folder)}" + (path == "" ? "" : $"&path={Uri.EscapeDataString(path)}");

    public static string Size(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }
        string[] units = ["kB", "MB", "GB", "TB", "PB"];
        double value = bytes / 1024.0;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString(value < 10 ? "0.0" : "0", Czech) + " " + units[unit];
    }

    public static string Time(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone).ToString("d. M. yyyy H:mm", Czech);

    public static string Number(long value) => value.ToString("N0", Czech);
}
