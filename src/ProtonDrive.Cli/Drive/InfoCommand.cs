using System.Globalization;
using System.Text.Json;
using NSkyLabs.ProtonDrive.Cli.Terminal;
using NSkyLabs.ProtonDrive.Core.Diagnostics;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>info &lt;path&gt;...</c>: shows everything Proton Drive knows about a file or folder in "My files".
/// </summary>
/// <remarks>
/// Values the uploader claims (size, modification time, SHA-1, extra metadata) are encrypted with the file and
/// cannot be checked without downloading it; the output says so where it matters.
/// </remarks>
internal static class InfoCommand
{
    public static string Usage => $"Usage: {AppInfo.CommandName} info <path>...";

    private const int LabelWidth = 19;

    public static Task<int> RunAsync(AuthenticatedContext context, IReadOnlyList<string> pathArguments, CancellationToken cancellationToken)
    {
        return RunAsync(context, pathArguments, Console.Out, Console.Error, TerminalOutput.OutputName, TerminalOutput.Message, cancellationToken);
    }

    /// <summary>
    /// Writes the details to <paramref name="output"/> and missing paths to <paramref name="error"/>, with
    /// <paramref name="safe"/> applied to every value (<paramref name="safeMessage"/> to errors), so the MCP server can
    /// collect them without the console.
    /// </summary>
    internal static async Task<int> RunAsync(
        AuthenticatedContext context,
        IReadOnlyList<string> pathArguments,
        TextWriter output,
        TextWriter error,
        Func<string, string> safe,
        Func<string, string> safeMessage,
        CancellationToken cancellationToken)
    {
        var browser = DriveBrowser.Create(context);
        var exitCode = 0;

        for (var i = 0; i < pathArguments.Count; i++)
        {
            var path = RemotePath.Parse(pathArguments[i]);
            Node node;
            try
            {
                node = await browser.ResolveAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (RemotePathNotFoundException ex) when (pathArguments.Count > 1)
            {
                // With several paths, report the missing one and go on with the rest.
                error.WriteLine(safeMessage(ex.Message));
                exitCode = 1;
                continue;
            }

            FolderContents? contents = null;
            if (node is FolderNode folder)
            {
                contents = await CountChildrenAsync(browser, folder, path, cancellationToken).ConfigureAwait(false);
            }

            if (i > 0)
            {
                output.WriteLine();
            }

            foreach (var (label, value) in Describe(path, node, contents))
            {
                output.WriteLine($"{(label + ":").PadRight(LabelWidth)}{safe(value)}");
            }
        }

        return exitCode;
    }

    /// <summary>What a folder directly holds (not counting trashed items or subfolders' contents).</summary>
    internal sealed record FolderContents(int Folders, int Files, long FileBytes);

    /// <summary>The lines shown for <paramref name="node"/>, in order. Lines without a value are left out.</summary>
    internal static List<(string Label, string Value)> Describe(RemotePath path, Node node, FolderContents? contents)
    {
        var lines = new List<(string, string)>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                lines.Add((label, value));
            }
        }

        Add("Path", path.ToString());
        Add("Name", DriveBrowser.GetName(node));

        switch (node)
        {
            case FileNode file:
            {
                var revision = file.ActiveRevision;
                Add("Type", $"{DescribeFileType(file.MediaType)} ({file.MediaType})");
                Add("Size", revision.ClaimedSize is { } size ? FormatBytes(size) : "unknown (the uploader did not record it)");
                Add("Modified", revision.ClaimedModificationTime is { } modified ? FormatTime(modified) : null);
                Add("Uploaded", FormatTime(revision.CreationTime));
                Add("Created", FormatTime(file.CreationTime));
                Add("Storage used", $"{FormatBytes(revision.StorageSize)} for this version, {FormatBytes(file.TotalStorageSize)} for all versions (encrypted)");
                Add("SHA-1", DescribeSha1(revision.ClaimedDigests));
                Add("Thumbnails", revision.Thumbnails.Count == 0
                    ? "none"
                    : string.Join(", ", revision.Thumbnails.Select(t => t.Type switch
                    {
                        ThumbnailType.Thumbnail => "thumbnail",
                        ThumbnailType.Preview => "preview",
                        var other => other.ToString().ToLowerInvariant(),
                    })));

                foreach (var property in revision.ClaimedAdditionalMetadata ?? [])
                {
                    Add($"  {property.Name}", DescribeJson(property.Value));
                }

                break;
            }

            case FolderNode:
                Add("Type", "Folder");
                if (contents is not null)
                {
                    Add("Contains", $"{Count(contents.Folders, "folder")}, {Count(contents.Files, "file")} ({FormatBytes(contents.FileBytes)}, not counting subfolders)");
                }

                Add("Created", FormatTime(node.CreationTime));
                break;

            default:
                Add("Type", node.GetType().Name.Replace("Node", string.Empty, StringComparison.Ordinal));
                Add("Created", FormatTime(node.CreationTime));
                break;
        }

        Add("Trashed", node.TrashTime is { } trashed ? FormatTime(trashed) : null);

        Add("Owner", node.OwnedBy.OrganizationName is { } organization
            ? $"{organization} (organization)"
            : node.OwnedBy.EmailAddress);
        Add("Sharing", (node.IsShared, node.IsSharedByUrl) switch
        {
            (_, true) => "shared, also by public link",
            (true, false) => "shared with people",
            _ => "not shared",
        });
        Add("Your access", DescribeRole(node.DirectRole));

        if (node.Membership is { } membership)
        {
            Add("Shared with you", $"by {DescribeAuthor(membership.SharedBy)} on {FormatTime(membership.InviteTime)}, as {DescribeRole(membership.Role)}");
        }

        Add("Name signed by", DescribeAuthor(node.NameAuthor));
        Add("Keys signed by", DescribeAuthor(node.KeyAuthor));
        if (node is FileNode { ActiveRevision.ContentAuthor: { } contentAuthor })
        {
            Add("Content signed by", DescribeAuthor(contentAuthor));
        }

        Add("ID", node.Uid.ToString());
        Add("Parent ID", node.ParentUid?.ToString());
        if (node is FileNode withRevision)
        {
            Add("Version ID", withRevision.ActiveRevision.Uid.ToString());
        }

        foreach (var error in node.Errors)
        {
            Add("Problem", FlattenMessage(error));
        }

        return lines;
    }

    /// <summary>The messages of an exception and its causes, joined with arrows, each repeated message once.</summary>
    internal static string FlattenMessage(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (messages.Count == 0 || messages[^1] != current.Message)
            {
                messages.Add(current.Message);
            }
        }

        return string.Join(" → ", messages);
    }

    internal static string FormatBytes(long bytes)
    {
        var exact = bytes.ToString("N0", CultureInfo.InvariantCulture) + (bytes == 1 ? " byte" : " bytes");
        if (bytes < 1024)
        {
            return exact;
        }

        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unit = -1;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value.ToString(value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture)} {units[unit]} ({exact})";
    }

    internal static string DescribeAuthor(Result<Author, UnverifiedAuthor> author)
    {
        if (author.TryGetValueElseError(out var verified, out var error))
        {
            return verified.TryGetIdentity(out var email) ? $"{email} (verified)" : "anonymous";
        }

        var claimed = error.ClaimedAuthor.TryGetIdentity(out var claimedEmail) ? claimedEmail : "anonymous";
        return $"NOT VERIFIED: claims to be {claimed} ({error.Exception?.Message.TrimEnd('.') ?? "the signature could not be checked"})";
    }

    internal static string DescribeSha1(FileContentDigests digests)
    {
        if (digests.Sha1 is not { } sha1 || sha1.IsEmpty)
        {
            return "not recorded";
        }

        var hex = Convert.ToHexStringLower(sha1.Span);
        return digests.Sha1Verified ? $"{hex} (checked by Proton Drive)" : $"{hex} (not checked)";
    }

    private static string DescribeRole(MemberRole role) => role switch
    {
        MemberRole.Inherited => "inherited from the folder above (or yours, in your own files)",
        MemberRole.Viewer => "viewer",
        MemberRole.Editor => "editor",
        MemberRole.Admin => "admin",
        _ => role.ToString().ToLowerInvariant(),
    };

    private static string DescribeFileType(string mediaType) => mediaType switch
    {
        "application/vnd.proton.doc" => "Proton Docs document (no content to download)",
        "application/vnd.proton.sheet" => "Proton Sheets spreadsheet (no content to download)",
        _ => "File",
    };

    private static string DescribeJson(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        _ => value.GetRawText(),
    };

    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";

    private static string FormatTime(DateTimeOffset time)
    {
        return time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
    }

    private static string FormatTime(DateTime utcTime)
    {
        return FormatTime(new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)));
    }

    private static async Task<FolderContents> CountChildrenAsync(DriveBrowser browser, FolderNode folder, RemotePath path, CancellationToken cancellationToken)
    {
        int folders = 0, files = 0;
        long bytes = 0;

        using var activity = Activity.Begin($"Counting items in {path}", "items");
        await foreach (var child in browser.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false))
        {
            activity.Increment();
            switch (child)
            {
                case FolderNode:
                    folders++;
                    break;
                case FileNode file:
                    files++;
                    bytes += file.ActiveRevision.ClaimedSize ?? file.ActiveRevision.StorageSize;
                    break;
            }
        }

        return new FolderContents(folders, files, bytes);
    }
}
