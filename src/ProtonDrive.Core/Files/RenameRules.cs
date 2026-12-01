using NSkyLabs.ProtonDrive.Core.Drive;

namespace NSkyLabs.ProtonDrive.Core.Files;

/// <summary>Why a new name cannot be used for a rename.</summary>
public enum NameProblem
{
    Empty,

    /// <summary>A name is not a path: moving to another folder is a move, not a rename.</summary>
    ContainsSlash,

    /// <summary>"." or "..".</summary>
    DotName,

    /// <summary>A line break, tab or other control character.</summary>
    ControlCharacters,
}

/// <summary>What a rename's new name must be: one name, kept in the item's folder.</summary>
internal static class RenameRules
{
    /// <summary>Why <paramref name="name"/> cannot be a new name, or null when it can.</summary>
    public static NameProblem? Check(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return NameProblem.Empty;
        }

        if (name.Contains('/'))
        {
            return NameProblem.ContainsSlash;
        }

        if (name is "." or "..")
        {
            return NameProblem.DotName;
        }

        return name.Any(char.IsControl) ? NameProblem.ControlCharacters : null;
    }

    /// <summary>A neutral description of the problem.</summary>
    public static string Describe(NameProblem problem, string name) => problem switch
    {
        NameProblem.Empty => "The new name is empty.",
        NameProblem.ContainsSlash => "The new name cannot contain '/'. A rename keeps the item in its folder.",
        NameProblem.DotName => $"'{name}' cannot be used as a name.",
        NameProblem.ControlCharacters => "The new name cannot contain control characters (such as a line break or tab).",
        _ => $"'{name}' cannot be used as a name.",
    };

    /// <summary>The path of <paramref name="path"/> after renaming it to <paramref name="newName"/>.</summary>
    public static RemotePath NewPath(RemotePath path, string newName)
    {
        return RemotePath.Parse(string.Join('/', path.Segments.Take(path.Segments.Count - 1).Append(newName)));
    }
}
