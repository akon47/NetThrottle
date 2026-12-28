using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml.Linq;
using NetThrottle.App.Services;
using NetThrottle.Core.Models;
using NetThrottle.Core.Settings;

namespace NetThrottle.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("NetThrottleTests").FullName;

    private string FilePath => Path.Combine(_folder, "settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Store_KeepsWhatWasSaved()
    {
        var store = new SettingsStore(FilePath);
        var settings = new AppSettings { Theme = "Light", Glass = "Mica" };
        settings.Rules.Add(new ThrottleRule { ProcessName = "a.exe", Protocol = ProtocolKind.Udp, DownloadBytesPerSec = 125 });
        store.Save(settings);
        store.Save(settings); // over an existing file

        var loaded = store.Load();
        Assert.Equal(("Light", "Mica"), (loaded.Theme, loaded.Glass));
        var rule = Assert.Single(loaded.Rules);
        Assert.Equal(("a.exe", ProtocolKind.Udp, 125L), (rule.ProcessName, rule.Protocol, rule.DownloadBytesPerSec));
        Assert.Equal([FilePath], Directory.GetFiles(_folder));
    }

    [Fact]
    public void Store_KeepsADamagedFileAside()
    {
        File.WriteAllText(FilePath, "{ \"rules\": [");
        Assert.Empty(new SettingsStore(FilePath).Load().Rules);
        Assert.Equal("{ \"rules\": [", File.ReadAllText(FilePath + ".bad"));
    }

    [Theory]
    [InlineData("{ \"rules\": null }")]
    [InlineData("{ \"rules\": [ null, { \"processName\": null }, { \"processName\": \" \" } ] }")]
    public void Store_IgnoresRulesWithoutAProcess(string json)
    {
        File.WriteAllText(FilePath, json);
        Assert.Empty(new SettingsStore(FilePath).Load().Rules);
    }

    [Fact]
    public void Store_ReadsTheSettingsOfTheFirstVersions()
    {
        File.WriteAllText(FilePath, """{ "version": 1, "engineEnabled": true, "rules": [ { "enabled": true, "processName": "a.exe", "protocol": 3, "uploadBytesPerSec": 5 } ] }""");
        var loaded = new SettingsStore(FilePath).Load();
        Assert.True(loaded.EngineEnabled);
        Assert.Equal(("System", "None"), (loaded.Theme, loaded.Glass));
        Assert.Single(loaded.Rules);
    }

    [Fact]
    public void LogonTask_RunsWithoutATimeLimitAndOnBattery()
    {
        const string exe = @"C:\Program Files\A & B\NetThrottle.exe";
        var task = XDocument.Parse(AutoStartService.BuildTask(exe, "S-1-5-21-1-2-3-1001").ToString());
        Assert.False(AutoStartService.IsOutdated(task, exe));

        XNamespace ns = task.Root!.Name.Namespace;
        Assert.Equal(exe, task.Descendants(ns + "Command").Single().Value);

        task.Descendants(ns + "ExecutionTimeLimit").Single().Value = "PT72H";
        Assert.True(AutoStartService.IsOutdated(task, exe));
        Assert.False(AutoStartService.IsOutdated(task, @"D:\Other\NetThrottle.exe"));
    }
}
