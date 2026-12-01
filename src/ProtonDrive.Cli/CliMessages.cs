namespace NSkyLabs.ProtonDrive.Cli;

/// <summary>Messages that tell the user which command to run: the libraries leave that to the app.</summary>
internal static class CliMessages
{
    public static string NotLoggedIn => $"Not logged in. Run '{AppInfo.CommandName} login' first.";

    /// <summary>An error's message, with the login hint when it is a missing login.</summary>
    public static string Describe(Exception ex) => ex is NotLoggedInException ? NotLoggedIn : ex.Message;
}
