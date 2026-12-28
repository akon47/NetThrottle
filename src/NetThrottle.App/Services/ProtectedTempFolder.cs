using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace NetThrottle.App.Services;

/// <summary>
/// A temporary folder that only administrators can write to. NetThrottle runs elevated; a file
/// it is going to execute must not lie in the user's own temp folder, where any program of
/// that user could replace it first.
/// </summary>
internal static class ProtectedTempFolder
{
    private const string Prefix = "NetThrottle-";

    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");

    public static string Create()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));

        var folder = new DirectoryInfo(Path.Combine(Root, Prefix + Guid.NewGuid().ToString("N")));
        folder.Create(security);
        return folder.FullName;
    }

    /// <summary>Removes what earlier updates left behind.</summary>
    public static void CleanUp()
    {
        try
        {
            foreach (string folder in Directory.EnumerateDirectories(Root, Prefix + "*"))
            {
                try { Directory.Delete(folder, recursive: true); }
                catch { /* an installer that is still running */ }
            }
        }
        catch
        {
            // Not allowed to list the folder: nothing to clean up either.
        }
    }
}
