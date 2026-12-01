using System.Globalization;
using NSkyLabs.ProtonDrive.Cli.Terminal;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>ls [path]</c>: lists one level of a folder in "My files" (or a single file).
/// </summary>
internal static class ListCommand
{
    public static async Task<int> RunAsync(DriveFiles files, string? pathArgument, CancellationToken cancellationToken)
    {
        var path = RemotePath.Parse(pathArgument).ToString();
        var items = await files.ListAsync(path, cancellationToken).ConfigureAwait(false);

        if (items.Count == 0)
        {
            Console.Error.WriteLine($"{path}: empty folder");
            return 0;
        }

        foreach (var line in Lines(items, TerminalOutput.OutputName))
        {
            Console.WriteLine(line);
        }

        return 0;
    }

    /// <summary>
    /// One line per item: type (<c>d</c> for a folder), modification time, size and name. <paramref name="name"/> makes
    /// a name safe to show where the lines go.
    /// </summary>
    internal static IEnumerable<string> Lines(IReadOnlyList<DriveItem> items, Func<string, string> name)
    {
        var rows = items.Select(i => (Item: i, Size: i.Size is { } size && i.Kind != DriveItemKind.Folder ? FormatSize(size) : "-")).ToList();
        var sizeWidth = Math.Max(4, rows.Count == 0 ? 0 : rows.Max(r => r.Size.Length));

        foreach (var (item, size) in rows)
        {
            var type = item.Kind switch
            {
                DriveItemKind.Folder => "d",
                DriveItemKind.File or DriveItemKind.Document => "-",
                _ => "?",
            };
            var modified = item.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var suffix = item.Kind == DriveItemKind.Folder ? "/" : string.Empty;
            yield return $"{type}  {modified}  {size.PadLeft(sizeWidth)}  {name(item.Name)}{suffix}";
        }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} B"
            : value.ToString(value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}
