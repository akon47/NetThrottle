using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;
using NetThrottle.App.Services;

namespace NetThrottle.Tests;

/// <summary>
/// Needs administrator rights and changes the machine (it writes the app's real logon task),
/// so it only runs on the build server.
/// </summary>
public class ElevatedTests
{
    public sealed class BuildServerFactAttribute : FactAttribute
    {
        public BuildServerFactAttribute()
        {
            bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            if (!elevated || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
                Skip = "Only on the build server, as administrator.";
        }
    }

    [BuildServerFact]
    public void ProtectedFolder_IsClosedToOrdinaryPrograms()
    {
        string folder = ProtectedTempFolder.Create();
        var rules = new DirectoryInfo(folder).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToList();

        Assert.Equal(2, rules.Count);
        Assert.All(rules, r => Assert.True(
            ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
            ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid)));

        File.WriteAllText(Path.Combine(folder, "setup.exe"), "");
        ProtectedTempFolder.CleanUp();
        Assert.False(Directory.Exists(folder));
    }

    [BuildServerFact]
    public void LogonTask_CanBeSwitchedOnAndOff()
    {
        AutoStartService.Set(true);
        try
        {
            Assert.True(AutoStartService.IsEnabled());
            var task = XDocument.Parse(AutoStartService.ReadTask()!);
            Assert.False(AutoStartService.IsOutdated(task, Environment.ProcessPath!));
            XNamespace ns = task.Root!.Name.Namespace;
            Assert.Equal(Environment.ProcessPath, task.Descendants(ns + "Command").Single().Value);
            Assert.Equal("HighestAvailable", task.Descendants(ns + "RunLevel").Single().Value);
        }
        finally
        {
            AutoStartService.Set(false);
        }
        Assert.False(AutoStartService.IsEnabled());
    }

    [BuildServerFact]
    public void LogonTask_OfAnOlderVersion_IsRepaired()
    {
        // The way versions up to 1.0.3 created it.
        using (var old = System.Diagnostics.Process.Start("schtasks.exe",
                   $"/Create /TN \"NetThrottle\" /TR \"\\\"{Environment.ProcessPath}\\\"\" /SC ONLOGON /RL HIGHEST /F"))
            old.WaitForExit();
        try
        {
            Assert.True(AutoStartService.IsOutdated(XDocument.Parse(AutoStartService.ReadTask()!), Environment.ProcessPath!));
            AutoStartService.RepairOutdatedTask();
            Assert.False(AutoStartService.IsOutdated(XDocument.Parse(AutoStartService.ReadTask()!), Environment.ProcessPath!));
        }
        finally
        {
            AutoStartService.Set(false);
        }
    }
}
