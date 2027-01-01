using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Tests.Hosting;

/// <summary>
/// The discovery files of running servers (<see cref="ServerDiscovery"/>), the command-line fallback for servers too old to
/// write one, the restart command and the card's build warning. All in a temp folder, with the OS questions faked.
/// </summary>
[TestFixture]
public class RunningServerDiscoveryTests
{
    private string _dir = "";

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "p4x-discovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static readonly DateTime Started = new(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
    private const string ServerCmdline = "/opt/p4x/Pulsar4X.Server.Host\0--web-demo\0--web-port\018085\0";

    private static ServerDiscoveryRecord Record(int pid) => new()
    {
        Pid = pid,
        ProcessStartUtc = Started,
        StartedUtc = Started.AddSeconds(3),
        Version = "1.0.0+abc",
        GamePort = 4200,
        Bind = "127.0.0.1",
        WebPort = 18085,
        WebBind = "127.0.0.1",
        WebUrl = "http://localhost:18085/",
        Scenario = "Pulsar4x.Scenario.EarlyTechMultiplayer3",
        WebDemo = true,
        Args = new[] { "--web-demo", "--web-port", "18085" },
        ExecutablePath = "/opt/p4x/Pulsar4X.Server.Host",
        EntryAssembly = "/opt/p4x/Pulsar4X.Server.Host.dll",
        WorkingDirectory = "/opt/p4x",
    };

    [Test]
    public void AWrittenFile_ReadsBackTheSame()
    {
        var written = Record(4242);
        ServerDiscovery.Write(_dir, written);
        string path = ServerDiscovery.FilePath(_dir, 4242);
        Assert.That(File.Exists(path), Is.True);
        Assert.That(Path.GetFileName(path), Is.EqualTo("4242.json"));

        var read = ServerDiscovery.TryRead(path)!;
        Assert.That(read.Args, Is.EqualTo(written.Args));
        Assert.That(read with { Args = written.Args }, Is.EqualTo(written));
        Assert.That(read.DisplayName, Is.EqualTo("Pulsar4x.Scenario.EarlyTechMultiplayer3"));
        Assert.That(read.Address, Is.EqualTo("http://localhost:18085/"));

        ServerDiscovery.Delete(_dir, 4242);
        Assert.That(File.Exists(path), Is.False);
    }

    [Test]
    public void ReadLive_KeepsTheLiveServer_AndDeletesDeadReusedForeignAndCorruptFiles()
    {
        ServerDiscovery.Write(_dir, Record(100));   // live
        ServerDiscovery.Write(_dir, Record(101));   // pid gone
        ServerDiscovery.Write(_dir, Record(102));   // pid reused: started at another time
        ServerDiscovery.Write(_dir, Record(103));   // pid alive, but another program
        File.WriteAllText(Path.Combine(_dir, "104.json"), "{ not json");
        File.WriteAllText(Path.Combine(_dir, "105.json"), "{\"Pid\": 0}");

        (bool, DateTime?) Probe(int pid) => pid switch
        {
            100 => (true, Started.AddSeconds(1)),   // within the 2 s allowed
            102 => (true, Started.AddMinutes(5)),
            103 => (true, Started),
            _ => (false, null),
        };
        string? Cmdline(int pid) => pid == 103 ? "/usr/bin/vim\0notes.txt\0" : ServerCmdline;

        var live = ServerDiscovery.ReadLive(_dir, Probe, Cmdline);

        Assert.That(live.ConvertAll(r => r.Pid), Is.EqualTo(new[] { 100 }));
        Assert.That(Directory.GetFiles(_dir), Is.EqualTo(new[] { ServerDiscovery.FilePath(_dir, 100) }));
    }

    [Test]
    public void IsLive_TrustsTheStartTime_WhenTheCommandLineCannotBeRead()
    {
        var r = Record(7);
        Assert.That(ServerDiscovery.IsLive(r, alive: true, startUtc: Started, commandLine: null), Is.True);
        Assert.That(ServerDiscovery.IsLive(r, alive: true, startUtc: null, commandLine: ServerCmdline), Is.True);
        Assert.That(ServerDiscovery.IsLive(r, alive: true, startUtc: Started.AddSeconds(3), commandLine: ServerCmdline), Is.False);
        Assert.That(ServerDiscovery.IsLive(r, alive: false, startUtc: Started, commandLine: ServerCmdline), Is.False);
    }

    [Test]
    public void ParseCommandLine_KnowsTheApphostAndTheDll_AndNothingElse()
    {
        Assert.That(ServerDiscovery.ParseCommandLine(new[] { "./Pulsar4X.Server.Host", "--web-demo" })?.Args, Is.EqualTo(new[] { "--web-demo" }));
        Assert.That(ServerDiscovery.ParseCommandLine(new[] { @"C:\p4x\Pulsar4X.Server.Host.exe", "--port", "1" })?.Args, Is.EqualTo(new[] { "--port", "1" }));
        var viaDotnet = ServerDiscovery.ParseCommandLine(new[] { "/usr/bin/dotnet", "exec", "/opt/p4x/Pulsar4X.Server.Host.dll", "--web-demo" });
        Assert.That(viaDotnet?.Dll, Is.EqualTo("/opt/p4x/Pulsar4X.Server.Host.dll"));
        Assert.That(viaDotnet?.Args, Is.EqualTo(new[] { "--web-demo" }));

        // A shell or an editor that merely names it, and dotnet running something else with it as an argument, are not it.
        Assert.That(ServerDiscovery.ParseCommandLine(new[] { "/bin/bash", "-c", "./Pulsar4X.Server.Host --web-demo" }), Is.Null);
        Assert.That(ServerDiscovery.ParseCommandLine(new[] { "vim", "Pulsar4X.Server.Host" }), Is.Null);
        Assert.That(ServerDiscovery.ParseCommandLine(new[] { "dotnet", "testhost.dll", "Pulsar4X.Server.Host.dll" }), Is.Null);
        Assert.That(ServerDiscovery.ParseCommandLine(Array.Empty<string>()), Is.Null);
    }

    [Test]
    public void FromCommandLine_ReadsAWebDemo_WithServerHostsDefaults()
    {
        var argv = ServerDiscovery.SplitCommandLine("./Pulsar4X.Server.Host\0--web-demo\0--web-port\018085\0");
        var r = ServerDiscovery.FromCommandLine(55, argv, "/opt/p4x", Started)!;

        Assert.That(r.FromProcessScan, Is.True);
        Assert.That(r.Version, Is.Null);
        Assert.That(r.WebDemo, Is.True);
        Assert.That(r.WebPort, Is.EqualTo(18085));
        Assert.That(r.WebUrl, Is.EqualTo("http://localhost:18085/"));
        Assert.That(r.Bind, Is.EqualTo("127.0.0.1"));
        Assert.That(r.GamePort, Is.EqualTo(0), "a web demo's game port is picked by the OS");
        Assert.That(r.Scenario, Is.EqualTo("Pulsar4x.Scenario.EarlyTechMultiplayer3"));
        Assert.That(r.Args, Is.EqualTo(new[] { "--web-demo", "--web-port", "18085" }));
        Assert.That(r.ExecutablePath, Is.EqualTo(Path.GetFullPath("./Pulsar4X.Server.Host", "/opt/p4x")));
        Assert.That(r.EntryAssembly, Is.EqualTo(Path.Combine(Path.GetFullPath("/opt/p4x"), "Pulsar4X.Server.Host.dll")));
        Assert.That(r.ViaDotnet, Is.False);
        Assert.That(r.ProcessStartUtc, Is.EqualTo(Started));
    }

    [Test]
    public void FromCommandLine_ReadsAHostedSave_ThroughDotnet()
    {
        var argv = new[] { "dotnet", "/opt/p4x/Pulsar4X.Server.Host.dll", "--save", "saves/Empire.json", "--port", "4300", "--bind", "0.0.0.0",
            "--admin-file", "hosting/Empire.admin.json", "--tokens", "hosting/Empire.tokens.json" };
        var r = ServerDiscovery.FromCommandLine(56, argv, "/home/p", null)!;

        Assert.That(r.ViaDotnet, Is.True);
        Assert.That(r.EntryAssembly, Is.EqualTo(Path.GetFullPath("/opt/p4x/Pulsar4X.Server.Host.dll")));
        Assert.That(r.GamePort, Is.EqualTo(4300));
        Assert.That(r.WebPort, Is.Null);
        Assert.That(r.WebUrl, Is.Null);
        Assert.That(r.Address, Is.EqualTo("localhost:4300"));
        Assert.That(r.DisplayName, Is.EqualTo("Empire"));
        Assert.That(r.AdminFile, Is.EqualTo(Path.GetFullPath("hosting/Empire.admin.json", "/home/p")));

        var hosted = RunningServerControl.ToHostedRecord(r);
        Assert.That(hosted.Pid, Is.EqualTo(56));
        Assert.That(hosted.Port, Is.EqualTo(4300));
        Assert.That(hosted.AdminFile, Is.EqualTo(r.AdminFile));
        Assert.That(hosted.TokensPath, Is.EqualTo(Path.GetFullPath("hosting/Empire.tokens.json", "/home/p")));
    }

    [Test]
    public void FromCommandLine_IsNull_ForAnotherProgram()
        => Assert.That(ServerDiscovery.FromCommandLine(1, new[] { "/usr/bin/python3", "-m", "http.server" }, "/", null), Is.Null);

    [Test]
    public void RestartCommand_UsesTheRecordedProgram_ElseTheClientsOwnServer()
    {
        var apphost = Record(9);
        var same = RunningServerControl.RestartCommand(apphost, _ => true, () => null, "dotnet")!.Value;
        Assert.That(same.FileName, Is.EqualTo("/opt/p4x/Pulsar4X.Server.Host"));
        Assert.That(same.Arguments, Is.EqualTo(new[] { "--web-demo", "--web-port", "18085" }));

        var viaDotnet = apphost with { ViaDotnet = true, ExecutablePath = "/usr/share/dotnet/dotnet" };
        var dll = RunningServerControl.RestartCommand(viaDotnet, _ => true, () => null, "dotnet")!.Value;
        Assert.That(dll.FileName, Is.EqualTo("/usr/share/dotnet/dotnet"));
        Assert.That(dll.Arguments, Is.EqualTo(new[] { "/opt/p4x/Pulsar4X.Server.Host.dll", "--web-demo", "--web-port", "18085" }));

        // The recorded program was deleted: this client's own (a dll here, so through the dotnet host).
        var located = RunningServerControl.RestartCommand(apphost, _ => false, () => new ServerHostExecutable("/new/Pulsar4X.Server.Host.dll", true), "/x/dotnet")!.Value;
        Assert.That(located.FileName, Is.EqualTo("/x/dotnet"));
        Assert.That(located.Arguments, Is.EqualTo(new[] { "/new/Pulsar4X.Server.Host.dll", "--web-demo", "--web-port", "18085" }));

        Assert.That(RunningServerControl.RestartCommand(apphost, _ => false, () => null, "dotnet"), Is.Null);
    }

    [Test]
    public void BuildWarning_SaysUnknownOlderDifferentOrRebuilt()
    {
        const string client = "1.2.0+77287ba6d";
        Assert.That(RunningServerText.BuildWarning(client, client, rebuiltSinceStart: false), Is.Null);
        Assert.That(RunningServerText.BuildWarning(null, client, false), Does.StartWith("Unknown build — probably older"));
        Assert.That(RunningServerText.BuildWarning("1.1.0+aaaaaaa", client, false), Is.EqualTo("Older build — restart to pick up changes"));
        Assert.That(RunningServerText.BuildWarning("1.2.0+aaaaaaa", client, false), Is.EqualTo("Different build — restart to pick up changes"));
        Assert.That(RunningServerText.BuildWarning("1.3.0+aaaaaaa", client, false), Is.EqualTo("Different build — restart to pick up changes"));
        Assert.That(RunningServerText.BuildWarning(client, client, rebuiltSinceStart: true), Does.StartWith("Rebuilt since it started"));
    }

    [Test]
    public void RunningServerScan_ReadsTheFolderBesideTheClientsAppData_Too()
    {
        var dirs = RunningServerScan.Directories(Path.Combine(_dir, "Pulsar4X", "Pulsar4X"));
        Assert.That(dirs[0], Is.EqualTo(ServerDiscovery.DefaultDirectory()));
        Assert.That(dirs, Does.Contain(Path.Combine(_dir, "Pulsar4X", "servers")));
        Assert.That(RunningServerScan.Directories(null), Is.EqualTo(new List<string> { ServerDiscovery.DefaultDirectory() }));
    }
}
