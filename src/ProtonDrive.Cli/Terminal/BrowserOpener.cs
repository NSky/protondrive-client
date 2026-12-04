using System.ComponentModel;
using System.Diagnostics;

namespace NSkyLabs.ProtonDrive.Cli.Terminal;

/// <summary>Opens an address in the user's default browser, where there is one; says whether it tried.</summary>
internal static class BrowserOpener
{
    public static bool TryOpen(Uri url)
    {
        try
        {
            ProcessStartInfo startInfo;
            if (OperatingSystem.IsWindows())
            {
                startInfo = new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true };
            }
            else if (OperatingSystem.IsMacOS())
            {
                startInfo = new ProcessStartInfo("/usr/bin/open") { ArgumentList = { url.AbsoluteUri } };
            }
            else
            {
                // Over SSH or on a server there is no desktop to open it on.
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
                    && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
                {
                    return false;
                }

                startInfo = new ProcessStartInfo("xdg-open") { ArgumentList = { url.AbsoluteUri } };
            }

            if (!startInfo.UseShellExecute)
            {
                // The browser's own messages would mix with the prompts.
                startInfo.RedirectStandardOutput = true;
                startInfo.RedirectStandardError = true;
            }

            using var process = Process.Start(startInfo);
            return process is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
