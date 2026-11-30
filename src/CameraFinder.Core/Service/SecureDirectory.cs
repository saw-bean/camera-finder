using System.Security.AccessControl;
using System.Security.Principal;

namespace CameraFinder.Core.Service;

/// <summary>
/// The service keeps its journal and log under %ProgramData%\CameraFinder. Normal users can create folders in
/// ProgramData, so before the service (LocalSystem) reads or writes there it makes sure the folder is a real folder
/// (not a junction or link pointing elsewhere), is owned by Administrators or SYSTEM, and only they can write to it.
/// A folder planted by a normal user is moved aside and recreated. Files not owned by Administrators/SYSTEM are never
/// trusted (a planted journal could otherwise make the service "undo" the adapter's real address).
/// </summary>
public static class SecureDirectory
{
    public static void Ensure(string dir, Action<string> log)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateDirectory(dir); return; }
        var info = new DirectoryInfo(dir);
        if (info.Exists && (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || !OwnedByAdmins(info.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))))
        {
            string aside = dir.TrimEnd('\\') + ".untrusted-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            log($"{dir} was not created by Camera Finder (owner or link check failed); moved to {aside}.");
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) info.Delete(); // removes the link only, not its target
            else info.MoveTo(aside);
        }
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.SetOwner(admins);
        if (!Directory.Exists(dir)) new DirectoryInfo(dir).Create(security);
        else new DirectoryInfo(dir).SetAccessControl(security);
    }

    /// <summary>True when the file is owned by Administrators or SYSTEM (always true off Windows).</summary>
    public static bool Trusted(string file)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(file)) return true;
        try
        {
            var fi = new FileInfo(file);
            return !fi.Attributes.HasFlag(FileAttributes.ReparsePoint) && OwnedByAdmins(fi.GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
        }
        catch (Exception) { return false; }
    }

    private static bool OwnedByAdmins(IdentityReference? owner) =>
        owner is SecurityIdentifier sid && (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
}
