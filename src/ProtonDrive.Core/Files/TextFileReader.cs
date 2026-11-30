using System.Text;
using NSkyLabs.ProtonDrive.Core.Auth;
using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk.Nodes;

namespace NSkyLabs.ProtonDrive.Core.Files;

internal enum TextReadOutcome
{
    /// <summary>The file is UTF-8 text: see <see cref="TextReadResult.Text"/>.</summary>
    Text,

    IsAFolder,

    /// <summary>Proton Docs and Sheets have no file content.</summary>
    NoFileContent,

    /// <summary>Larger than the limit given; <see cref="TextReadResult.Size"/> is its size when known.</summary>
    TooLarge,

    NotUtf8,

    /// <summary>The file contains NUL bytes, so it is not text.</summary>
    Binary,
}

internal sealed record TextReadResult(TextReadOutcome Outcome)
{
    public bool Ok => Outcome == TextReadOutcome.Text;

    /// <summary>The file's text when <see cref="Ok"/>; empty otherwise.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The file's size, for <see cref="TextReadOutcome.TooLarge"/> when it is known.</summary>
    public long? Size { get; init; }
}

/// <summary>Reads a small text file from Proton Drive into memory, for an app to show or pass on. Nothing is written to disk.</summary>
internal static class TextFileReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static async Task<TextReadResult> ReadAsync(AuthenticatedContext context, string remotePath, long maxBytes, CancellationToken cancellationToken)
    {
        var browser = DriveBrowser.Create(context);
        var node = await browser.ResolveAsync(RemotePath.Parse(remotePath), cancellationToken).ConfigureAwait(false);

        if (node is not FileNode file)
        {
            return new TextReadResult(TextReadOutcome.IsAFolder);
        }

        if (file.MediaType is "application/vnd.proton.doc" or "application/vnd.proton.sheet")
        {
            return new TextReadResult(TextReadOutcome.NoFileContent);
        }

        var size = file.ActiveRevision.ClaimedSize;
        if (size > maxBytes)
        {
            return new TextReadResult(TextReadOutcome.TooLarge) { Size = size };
        }

        using var buffer = new LimitedMemoryStream(maxBytes);
        try
        {
            using var downloader = await browser.Client.GetFileDownloaderAsync(file.ActiveRevision.Uid, cancellationToken).ConfigureAwait(false);
            var controller = downloader.DownloadToStream(buffer, (_, _) => { }, cancellationToken);
            await using (controller.ConfigureAwait(false))
            {
                await controller.Completion.ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (buffer.LimitExceeded && ex is not OperationCanceledException)
        {
            // The file claimed a smaller size than it has: its real size is not known, only that it is too large.
            return new TextReadResult(TextReadOutcome.TooLarge);
        }

        return Decode(buffer.ToArray());
    }

    /// <summary>The text of <paramref name="content"/>, or why it is not text (invalid UTF-8, or NUL bytes).</summary>
    internal static TextReadResult Decode(byte[] content)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return new TextReadResult(TextReadOutcome.NotUtf8);
        }

        if (text.Contains('\0'))
        {
            return new TextReadResult(TextReadOutcome.Binary);
        }

        return new TextReadResult(TextReadOutcome.Text) { Text = text.StartsWith('\uFEFF') ? text[1..] : text };
    }

    /// <summary>A memory stream that refuses to grow past a limit, so a file that claims a small size cannot fill memory.</summary>
    internal sealed class LimitedMemoryStream(long limit) : MemoryStream
    {
        public bool LimitExceeded { get; private set; }

        // MemoryStream's span overloads call the array overload in a subclass, so each overload calls its own base.
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length);
            base.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Check(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override void WriteByte(byte value)
        {
            Check(1);
            base.WriteByte(value);
        }

        private void Check(int count)
        {
            if (Position + count > limit)
            {
                LimitExceeded = true;
                throw new IOException($"More than {limit} bytes.");
            }
        }
    }
}
