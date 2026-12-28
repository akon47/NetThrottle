using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace NetThrottle.App.Services;

/// <summary>
/// "Start with Windows" via a Scheduled Task. Because NetThrottle runs elevated,
/// a logon task with "highest privileges" launches it at sign-in without a UAC
/// prompt (a plain Run key entry would be blocked for an elevated app).
/// </summary>
public static class AutoStartService
{
    private const string TaskName = "NetThrottle";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static bool IsEnabled() => Run(out _, "/Query", "/TN", TaskName) == 0;

    public static void Set(bool enabled)
    {
        if (!enabled)
        {
            Run(out _, "/Delete", "/TN", TaskName, "/F");
            return;
        }

        if (Environment.ProcessPath is not { Length: > 0 } exe) return;
        string? folder = null;
        try
        {
            folder = ProtectedTempFolder.Create();
            string file = Path.Combine(folder, "task.xml");
            File.WriteAllText(file, BuildTask(exe, WindowsIdentity.GetCurrent().User!.Value).ToString(), Encoding.Unicode);
            Run(out _, "/Create", "/TN", TaskName, "/XML", file, "/F");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Creating the logon task failed: " + ex.Message);
        }
        finally
        {
            if (folder is not null)
                try { Directory.Delete(folder, recursive: true); } catch { /* cleaned up at the next start */ }
        }
    }

    /// <summary>
    /// Tasks written by versions up to 1.0.3 end the app after three days and do not start it
    /// on battery power. Writes this copy's task again when it still looks like that.
    /// </summary>
    public static void RepairOutdatedTask()
    {
        if (ReadTask() is not { } xml || Environment.ProcessPath is not { } exe) return;
        try
        {
            if (IsOutdated(XDocument.Parse(xml), exe)) Set(true);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentException)
        {
            // Not a task we can read; leave it alone.
        }
    }

    /// <summary>The definition of the logon task, or null when there is none.</summary>
    internal static string? ReadTask() =>
        Run(out string xml, "/Query", "/TN", TaskName, "/XML") == 0 && xml.IndexOf('<') is >= 0 and var start ? xml[start..] : null;

    internal static bool IsOutdated(XDocument task, string exe)
    {
        string? command = task.Descendants(Ns + "Command").FirstOrDefault()?.Value.Trim('"');
        if (!string.Equals(command, exe, StringComparison.OrdinalIgnoreCase)) return false; // another copy's task
        var settings = task.Root?.Element(Ns + "Settings");
        return settings?.Element(Ns + "ExecutionTimeLimit")?.Value != "PT0S"
            || settings.Element(Ns + "DisallowStartIfOnBatteries")?.Value != "false";
    }

    internal static XDocument BuildTask(string exe, string userSid) => new(
        new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "Triggers",
                new XElement(Ns + "LogonTrigger",
                    new XElement(Ns + "Enabled", "true"),
                    new XElement(Ns + "UserId", userSid))),
            new XElement(Ns + "Principals",
                new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(Ns + "UserId", userSid),
                    new XElement(Ns + "LogonType", "InteractiveToken"),
                    new XElement(Ns + "RunLevel", "HighestAvailable"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(Ns + "Priority", "5")),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(Ns + "Exec",
                    new XElement(Ns + "Command", exe)))));

    private static int Run(out string output, params string[] arguments)
    {
        output = string.Empty;
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            if (process is null) return -1;
            process.ErrorDataReceived += static (_, _) => { };
            process.BeginErrorReadLine();
            var read = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000)) return -1;
            output = read.GetAwaiter().GetResult();
            return process.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}
