using System.Reflection;
using NSkyLabs.ProtonDrive.Core;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>
/// The libraries' public API, for apps other than the CLI. It is kept small on purpose and uses its own types, never
/// the Proton SDK's, so SDK upgrades do not break the apps. Adding a public type means adding it here.
/// </summary>
public sealed class PublicApiTests
{
    private static readonly Assembly[] Libraries = [typeof(ProtonDriveOptions).Assembly, typeof(SyncFolders).Assembly];

    [Fact]
    public void The_public_types_are_the_ones_meant_to_be_public()
    {
        string[] expected =
        [
            // Account and files (Core).
            "NSkyLabs.ProtonDrive.DeleteResult",
            "NSkyLabs.ProtonDrive.DeletedItem",
            "NSkyLabs.ProtonDrive.DeletionItem",
            "NSkyLabs.ProtonDrive.DeletionPlan",
            "NSkyLabs.ProtonDrive.DriveFiles",
            "NSkyLabs.ProtonDrive.DriveItem",
            "NSkyLabs.ProtonDrive.DriveItemKind",
            "NSkyLabs.ProtonDrive.FolderCreation",
            "NSkyLabs.ProtonDrive.ITransferEvents",
            "NSkyLabs.ProtonDrive.LogoutResult",
            "NSkyLabs.ProtonDrive.MoveResult",
            "NSkyLabs.ProtonDrive.MovedItem",
            "NSkyLabs.ProtonDrive.ProtonApiErrorKind",
            "NSkyLabs.ProtonDrive.ProtonDriveAccount",
            "NSkyLabs.ProtonDrive.ProtonDriveApiException",
            "NSkyLabs.ProtonDrive.ProtonDriveSession",
            "NSkyLabs.ProtonDrive.TransferOutcome",
            "NSkyLabs.ProtonDrive.TransferPlan",
            "NSkyLabs.ProtonDrive.TransferredFile",
            "NSkyLabs.ProtonDrive.Core.ProtonDriveOptions",
            "NSkyLabs.ProtonDrive.Core.Auth.ILoginPrompter",
            "NSkyLabs.ProtonDrive.Core.Auth.ILoginStorageConsent",
            "NSkyLabs.ProtonDrive.Core.Auth.NotLoggedInException",
            "NSkyLabs.ProtonDrive.Core.Diagnostics.Activity",
            "NSkyLabs.ProtonDrive.Core.Diagnostics.ActivityStep",
            "NSkyLabs.ProtonDrive.Core.Diagnostics.ActivityTracker",
            "NSkyLabs.ProtonDrive.Core.Drive.RemotePathNotFoundException",
            "NSkyLabs.ProtonDrive.Core.Files.DeleteProblem",
            "NSkyLabs.ProtonDrive.Core.Files.DeleteProblemKind",
            "NSkyLabs.ProtonDrive.Core.Files.DeleteStep",
            "NSkyLabs.ProtonDrive.Core.Files.DownloadRefusal",
            "NSkyLabs.ProtonDrive.Core.Files.DownloadTargetException",
            "NSkyLabs.ProtonDrive.Core.Files.MkdirProblem",
            "NSkyLabs.ProtonDrive.Core.Files.MkdirProblemKind",
            "NSkyLabs.ProtonDrive.Core.Files.MoveProblem",
            "NSkyLabs.ProtonDrive.Core.Files.MoveProblemKind",
            "NSkyLabs.ProtonDrive.Core.Files.NameProblem",
            "NSkyLabs.ProtonDrive.Core.Files.SyncedFolder",
            "NSkyLabs.ProtonDrive.Core.Files.TextReadOutcome",
            "NSkyLabs.ProtonDrive.Core.Files.TextReadResult",
            "NSkyLabs.ProtonDrive.Core.Files.TransferFailure",
            "NSkyLabs.ProtonDrive.Core.Files.TransferFailureKind",
            "NSkyLabs.ProtonDrive.Core.Files.UploadRefusal",
            "NSkyLabs.ProtonDrive.Core.Files.UploadTargetException",

            // Sync.
            "NSkyLabs.ProtonDrive.ISyncEvents",
            "NSkyLabs.ProtonDrive.SyncChange",
            "NSkyLabs.ProtonDrive.SyncChangeKind",
            "NSkyLabs.ProtonDrive.SyncFolder",
            "NSkyLabs.ProtonDrive.SyncFolderAdded",
            "NSkyLabs.ProtonDrive.SyncFolderNotFoundException",
            "NSkyLabs.ProtonDrive.SyncFolderRefusal",
            "NSkyLabs.ProtonDrive.SyncFolderRefusedException",
            "NSkyLabs.ProtonDrive.SyncFolders",
            "NSkyLabs.ProtonDrive.SyncOutcome",
            "NSkyLabs.ProtonDrive.SyncRunOptions",
            "NSkyLabs.ProtonDrive.SyncRunResult",
        ];

        var actual = Libraries.SelectMany(a => a.GetExportedTypes()).Select(t => t.FullName!).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual);
    }

    [Fact]
    public void No_public_signature_uses_a_proton_sdk_type()
    {
        var offenders = new List<string>();
        foreach (var type in Libraries.SelectMany(a => a.GetExportedTypes()))
        {
            foreach (var used in SignatureTypes(type))
            {
                if (IsSdkType(used))
                {
                    offenders.Add($"{type.FullName} uses {used.FullName}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_public_sync_enums_cover_every_engine_value()
    {
        Assert.Equal(Enum.GetNames<SyncPassOutcome>(), Enum.GetNames<SyncOutcome>());
        Assert.Equal(Enum.GetNames<SyncActionKind>(), Enum.GetNames<SyncChangeKind>());
    }

    private static bool IsSdkType(Type type) =>
        type.Assembly.GetName().Name is { } name && name.StartsWith("Proton.", StringComparison.Ordinal);

    /// <summary>Every type a public type shows to its users: base types, and public members' types (generic arguments included).</summary>
    private static IEnumerable<Type> SignatureTypes(Type type)
    {
        const BindingFlags Visible = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var shown = new List<Type?> { type.BaseType };
        shown.AddRange(type.GetInterfaces());

        foreach (var member in type.GetMembers(Visible))
        {
            switch (member)
            {
                case MethodBase method:
                    shown.AddRange(method.GetParameters().Select(p => p.ParameterType));
                    if (method is MethodInfo info)
                    {
                        shown.Add(info.ReturnType);
                    }

                    break;
                case PropertyInfo property:
                    shown.Add(property.PropertyType);
                    break;
                case FieldInfo field:
                    shown.Add(field.FieldType);
                    break;
                case EventInfo @event:
                    shown.Add(@event.EventHandlerType);
                    break;
            }
        }

        return shown.OfType<Type>().SelectMany(Expand).Distinct();

        static IEnumerable<Type> Expand(Type t)
        {
            if (t.HasElementType)
            {
                return Expand(t.GetElementType()!);
            }

            return t.IsGenericType ? [t, .. t.GetGenericArguments().SelectMany(Expand)] : [t];
        }
    }
}
