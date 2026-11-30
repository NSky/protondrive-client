using System.Text;
using NSkyLabs.ProtonDrive.Core.Auth;
using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk.Nodes;

namespace NSkyLabs.ProtonDrive.Core.Files;

/// <summary>Reads a small text file from Proton Drive into memory, for <c>read_text_file</c>. Nothing is written to disk.</summary>
internal static class TextFileReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static async Task<(bool Ok, string Text)> ReadAsync(AuthenticatedContext context, string remotePath, long maxBytes, CancellationToken cancellationToken)
    {
        var browser = DriveBrowser.Create(context);
        var node = await browser.ResolveAsync(RemotePath.Parse(remotePath), cancellationToken).ConfigureAwait(false);

        if (node is not FileNode file)
        {
            return (false, $"{remotePath} is a folder. Use list_folder to see what is in it.");
        }

        if (file.MediaType is "application/vnd.proton.doc" or "application/vnd.proton.sheet")
        {
            return (false, $"{remotePath} is a Proton Docs or Sheets file. It has no file content to read.");
        }

        var size = file.ActiveRevision.ClaimedSize;
        if (size > maxBytes)
        {
            return (false, $"{remotePath} is {size:N0} bytes; this server reads files up to {maxBytes:N0} bytes (--max-read).");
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
            return (false, $"{remotePath} is larger than {maxBytes:N0} bytes; this server reads files up to that size (--max-read).");
        }

        return Decode(remotePath, buffer.ToArray());
    }

    /// <summary>The text of <paramref name="content"/>, or why it is not text (invalid UTF-8, or NUL bytes).</summary>
    internal static (bool Ok, string Text) Decode(string remotePath, byte[] content)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return (false, $"{remotePath} is not UTF-8 text. Use download to save it into the local folder instead.");
        }

        if (text.Contains('\0'))
        {
            return (false, $"{remotePath} looks like a binary file. Use download to save it into the local folder instead.");
        }

        return (true, text.StartsWith('﻿') ? text[1..] : text);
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
