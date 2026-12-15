using System.Text;
using SentryBox.Core.Monitor;

namespace SentryBox.Core.Tests;

/// <summary>Los mismos casos que LinuxMonitorTests, WindowsMonitorTests y MonitorHistoryTests de la Mac.</summary>
public class MonitorParseTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    internal const string Ubuntu =
        "os=Ubuntu 24.04.1 LTS\nkernel=6.8.0-45-generic\nuptime=1234567.89\nload=0.52 0.41 0.30\ncores=4\ncpu=12.5\n" +
        "mem_total_kb=8048000\nmem_available_kb=3100000\nswap_total_kb=2097148\nswap_free_kb=1900000\n" +
        "disk=50620216\t46100000\t4520216\t/\ndisk=515010816\t206004326\t309006490\t/data\n" +
        "proc=4211\t38.0\t1153434\tnode\nproc=812\t12.0\t614400\tpostgres\nproc=1\t4.0\t12000\tsystemd\n" +
        "proc=900\t3.5\t50000\tdockerd\nproc=901\t2.0\t40000\tcontainerd\nproc=1200\t1.0\t30000\tsshd\n" +
        "proc=1300\t0.5\t20000\tcron\nproc=1400\t0.5\t10000\tredis-server\nproc=1500\t0.0\t9000\tbash\n" +
        "proc=1600\t0.0\t8000\ttop\nprocsource=top\n";

    [Fact]
    public void ParsesUbuntuSample()
    {
        var s = LinuxMonitor.Parse(Ubuntu, Now);
        Assert.Equal(Now, s.Date);
        Assert.Equal(12.5, s.CpuPercent);
        Assert.Equal(4, s.Cores);
        Assert.Equal(8048000L * 1024, s.MemTotal);
        Assert.Equal((8048000L - 3100000) * 1024, s.MemUsed);
        Assert.InRange(s.SwapPercent ?? 0, 9.3, 9.5);
        Assert.Equal([0.52, 0.41, 0.30], s.Load!);
        Assert.Equal(1234567.89, s.Uptime);
        Assert.Equal("Ubuntu 24.04.1 LTS (6.8.0-45-generic)", s.System);
        Assert.Equal(["/", "/data"], s.Disks.Select(d => d.Name));
        Assert.Equal(10, s.Processes.Count);
        Assert.Equal(new ProcessUsage(4211, "node", 38, 1153434L * 1024), s.Processes[0]);
        Assert.False(s.ProcessesApproximate);
        Assert.InRange(s.MemPercent, 61.4, 61.6);
        Assert.Equal("/", s.FullestDisk?.Name);
    }

    /// <summary>
    /// Un NAS QNAP (BusyBox, df sin -x): particiones de sistema pequeñas casi llenas y el volumen de datos
    /// repetido por montajes internos. El «disco más lleno» tiene que ser el volumen de datos.
    /// </summary>
    [Fact]
    public void QnapUsesDataVolumeNotSystemPartitions()
    {
        var qnap = Ubuntu
            .Replace("disk=50620216\t46100000\t4520216\t/\ndisk=515010816\t206004326\t309006490\t/data\n",
                "disk=7931\t46\t7885\t/mnt/boot_config\n" +
                "disk=505300\t210952\t294348\t/mnt/HDA_ROOT\n" +
                "disk=3960420\t0\t3960420\t/sys/fs/cgroup\n" +
                "disk=38719148064\t24511102252\t14207505140\t/share/CACHEDEV1_DATA\n" +
                "disk=426660\t395396\t31264\t/mnt/ext\n" +
                "disk=38719148064\t24511102252\t14207505140\t/share/CACHEDEV1_DATA/.qpkg/HD_Station/usr\n");
        var s = LinuxMonitor.Parse(qnap, Now);
        Assert.Equal(["/mnt/boot_config", "/mnt/HDA_ROOT", "/share/CACHEDEV1_DATA", "/mnt/ext"], s.Disks.Select(d => d.Name));
        Assert.Equal("/share/CACHEDEV1_DATA", s.FullestDisk?.Name);
        Assert.InRange(s.FullestDisk!.Percent, 63, 64);
        Assert.Equal("/share/CACHEDEV1_DATA", s.DisksForDisplay.First().Name);
        // Solo particiones pequeñas: cuenta la más llena.
        Assert.Equal("/mnt/ext", LinuxMonitor.Parse(string.Join('\n', qnap.Split('\n').Where(l => !l.Contains("CACHEDEV1_DATA"))), Now).FullestDisk?.Name);
    }

    [Fact]
    public void LinuxEdgeCases()
    {
        var d = LinuxMonitor.Parse(Ubuntu.Replace("disk=515010816\t206004326\t309006490\t/data", "disk=100\t50\t50\t/mnt/mi disco"), Now).Disks[^1];
        Assert.Equal(new DiskUsage("/mnt/mi disco", 100 * 1024, 50 * 1024), d);
        Assert.Equal(50, d.Percent);
        Assert.Null(LinuxMonitor.Parse(Ubuntu.Replace("swap_total_kb=2097148", "swap_total_kb=0").Replace("swap_free_kb=1900000", "swap_free_kb=0"), Now).SwapPercent);
        Assert.True(LinuxMonitor.Parse(Ubuntu.Replace("procsource=top", "procsource=ps"), Now).ProcessesApproximate);
        Assert.Equal(12.5, LinuxMonitor.Parse(Ubuntu.Replace("cpu=12.5", "cpu=12,5"), Now).CpuPercent);
        // Saltos de línea de Windows por si acaso.
        Assert.Equal(4, LinuxMonitor.Parse(Ubuntu.Replace("\n", "\r\n"), Now).Cores);
        Assert.Throws<MonitorException>(() => LinuxMonitor.Parse("", Now));
        Assert.Throws<MonitorException>(() => LinuxMonitor.Parse(Ubuntu.Replace("mem_total_kb=8048000\n", ""), Now));
    }

    [Fact]
    public void LinuxScriptIsTheMacOne()
    {
        Assert.StartsWith("LC_ALL=C", MonitorScripts.Linux);
        Assert.DoesNotContain("bash", MonitorScripts.Linux);
        Assert.DoesNotContain("\r", MonitorScripts.Linux);
        Assert.Contains("procsource=top", MonitorScripts.Linux);
    }

    internal const string Ws2019 = """{"os":"Microsoft Windows Server 2019 Standard","cores":4,"cpu":12,"memTotalKB":16776692,"memFreeKB":6291456,"uptimeSec":1036800,"disks":[{"name":"C:","total":214748364800,"free":53687091200},{"name":"D:","total":536870912000,"free":429496729600}],"procs":[{"pid":2200,"name":"sqlservr","cpu":8.5,"mem":4294967296},{"pid":3100,"name":"w3wp","cpu":2,"mem":524288000}]}""";

    [Fact]
    public void ParsesWindowsSample()
    {
        var s = WindowsMonitor.Parse(Ws2019, Now);
        Assert.Equal(4, s.Cores);
        Assert.Equal(12, s.CpuPercent);
        Assert.Equal(16776692L * 1024, s.MemTotal);
        Assert.Equal((16776692L - 6291456) * 1024, s.MemUsed);
        Assert.Equal([new DiskUsage("C:", 214748364800, 214748364800 - 53687091200), new DiskUsage("D:", 536870912000, 536870912000 - 429496729600)], s.Disks);
        Assert.Equal(1036800, s.Uptime);
        Assert.Equal("Microsoft Windows Server 2019 Standard", s.System);
        Assert.Null(s.Load);
        Assert.Null(s.SwapPercent);
        Assert.Equal(new ProcessUsage(2200, "sqlservr", 8.5, 4294967296), s.Processes[0]);
    }

    [Fact]
    public void WindowsEdgeCases()
    {
        var one = """{"os":"Windows Server 2012 R2","cores":2,"cpu":5,"memTotalKB":4194304,"memFreeKB":1048576,"uptimeSec":60,"disks":{"name":"C:","total":100,"free":40},"procs":{"pid":4,"name":"System","cpu":1,"mem":1024}}""";
        var s = WindowsMonitor.Parse(one, Now);
        Assert.Equal(60, Assert.Single(s.Disks).Used);
        Assert.Equal("System", Assert.Single(s.Processes).Name);
        Assert.Throws<MonitorException>(() => WindowsMonitor.Parse("#< CLIXML", Now));
        Assert.Throws<MonitorException>(() => WindowsMonitor.Parse("""{"os":"x","cpu":1}""", Now));
        Assert.Equal(4, WindowsMonitor.Parse("\r\n" + Ws2019 + "\r\n", Now).Cores);
    }

    [Fact]
    public void EncodedCommandIsUtf16Base64AndShort()
    {
        var cmd = WindowsMonitor.RemoteCommand;
        Assert.StartsWith("powershell -NoProfile -NonInteractive -EncodedCommand ", cmd);
        Assert.Equal(MonitorScripts.Windows, Encoding.Unicode.GetString(Convert.FromBase64String(cmd.Split(' ')[^1])));
        Assert.True(cmd.Length < 8191);
        foreach (var bad in new[] { "-Depth", "Get-ComputerInfo", "-AsHashtable" }) Assert.DoesNotContain(bad, MonitorScripts.Windows);
    }

    internal static MonitorSample Sample(int i, double cpu = 34) => new(
        DateTimeOffset.FromUnixTimeSeconds(i), cpu, 4, 8L * 1_073_741_824, (long)(4.6 * 1_073_741_824), null,
        [new DiskUsage("/", (long)(37.5 * 1_073_741_824), (long)(25.5 * 1_073_741_824))], null,
        14 * 86400 + 6 * 3600 + 120, "Linux", [], false);

    [Fact]
    public void HistoryKeepsLast120()
    {
        var h = new MonitorHistory();
        for (var i = 0; i < 130; i++) h.Append(Sample(i));
        Assert.Equal(120, h.Samples.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(10), h.Samples[0].Date);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(129), h.Latest?.Date);
        Assert.Equal([DateTimeOffset.FromUnixTimeSeconds(128), DateTimeOffset.FromUnixTimeSeconds(129)], h.Recent(2).Select(s => s.Date));
        Assert.Null(new MonitorHistory().Latest);
    }

    [Fact]
    public void LevelsAndTexts()
    {
        Assert.Equal(MetricLevel.Normal, MetricLevels.Of(75));
        Assert.Equal(MetricLevel.Warning, MetricLevels.Of(75.1));
        Assert.Equal(MetricLevel.Warning, MetricLevels.Of(90));
        Assert.Equal(MetricLevel.Critical, MetricLevels.Of(90.1));
        Assert.Equal("14d 6h", MonitorFormat.Uptime(14 * 86400 + 6 * 3600 + 120));
        Assert.Equal("5h 12m", MonitorFormat.Uptime(5 * 3600 + 12 * 60 + 5));
        Assert.Equal("3m", MonitorFormat.Uptime(200));
        Assert.Equal("0m", MonitorFormat.Uptime(20));
        Assert.Equal("CPU 34 % · RAM 57 % (4,6/8 GB) · Disco / 68 % (12 GB libres) · encendido 14 d 6 h", MonitorFormat.Summary(Sample(0)));
        var now = DateTimeOffset.FromUnixTimeSeconds(1000);
        Assert.Equal("hace 3 s", MonitorFormat.Age(DateTimeOffset.FromUnixTimeSeconds(997), now));
        Assert.Equal("hace 4 min", MonitorFormat.Age(DateTimeOffset.FromUnixTimeSeconds(760), now));
        Assert.Equal("hace 2 h", MonitorFormat.Age(DateTimeOffset.FromUnixTimeSeconds(1000 - 7300), now));
        Assert.Equal("12 GB", MonitorFormat.Bytes(12L * 1_073_741_824));
        Assert.Equal("4,6 GB", MonitorFormat.Bytes(4_939_212_390));
        Assert.Equal("600 MB", MonitorFormat.Bytes(600L * 1_048_576));
    }
}

public class MonitorCenterTests
{
    private sealed class FakeReader : IMonitorReader
    {
        public readonly List<(Guid Id, bool Watch)> Calls = [];
        public readonly List<Guid> Released = [];
        public Func<Server, bool, Task<MonitorReading>> Handler = (_, _) => Task.FromResult(new MonitorReading(MonitorParseTests.Sample(1), null));

        public Task<MonitorReading> Read(Server server, bool watch, CancellationToken ct)
        {
            lock (Calls) Calls.Add((server.Id, watch));
            return Handler(server, watch);
        }

        public void Release(Guid serverId) { lock (Released) Released.Add(serverId); }
    }

    private static Server Ssh(string name, bool watch = false, string host = "192.0.2.1") =>
        new(Guid.NewGuid(), name, "", host, ServerOS.Linux, new SshAccess(22, "root", new SshAuth.Agent()), Watch: watch);

    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public async Task PollsOnlyLiveOrWatchedServersWithSsh()
    {
        var reader = new FakeReader();
        var center = new MonitorCenter(reader);
        Server a = Ssh("a"), b = Ssh("b"), c = new(Guid.NewGuid(), "c", "", "h", ServerOS.Linux);
        center.Tick([a, b, c], new HashSet<Guid> { a.Id, c.Id }, T0);
        await center.Drain();
        Assert.Equal([(a.Id, false)], reader.Calls);
        Assert.Equal(MonitorStateKind.Live, center.State(a.Id).Kind);
        Assert.Equal(MonitorStateKind.Idle, center.State(b.Id).Kind);
        Assert.NotNull(center.History(a.Id)?.Latest);
    }

    [Fact]
    public async Task RespectsIntervals()
    {
        var reader = new FakeReader();
        var center = new MonitorCenter(reader);
        Server live = Ssh("live"), watched = Ssh("w", watch: true);
        var set = new HashSet<Guid> { live.Id };
        foreach (var s in new[] { 0, 1, 4, 5, 30, 59, 60 })
        {
            center.Tick([live, watched], set, T0.AddSeconds(s));
            await center.Drain();
        }
        Assert.Equal(4, reader.Calls.Count(c => c.Id == live.Id)); // 0, 5, 30 y 59
        Assert.Equal(2, reader.Calls.Count(c => c.Id == watched.Id)); // 0 y 60
        Assert.All(reader.Calls.Where(c => c.Id == watched.Id), c => Assert.True(c.Watch));
    }

    [Fact]
    public async Task NoOverlapAndSlowServerDoesNotBlockOthers()
    {
        var reader = new FakeReader();
        var gate = new TaskCompletionSource<MonitorReading>();
        Server slow = Ssh("slow"), fast = Ssh("fast");
        reader.Handler = (s, _) => s.Id == slow.Id ? gate.Task : Task.FromResult(new MonitorReading(MonitorParseTests.Sample(1), null));
        var center = new MonitorCenter(reader);
        var live = new HashSet<Guid> { slow.Id, fast.Id };
        center.Tick([slow, fast], live, T0);
        await Task.Delay(50);
        center.Tick([slow, fast], live, T0.AddSeconds(10));
        await Task.Delay(50);
        Assert.Equal(1, reader.Calls.Count(c => c.Id == slow.Id));
        Assert.Equal(2, reader.Calls.Count(c => c.Id == fast.Id));
        gate.SetResult(new MonitorReading(MonitorParseTests.Sample(2), null));
        await center.Drain();
    }

    [Fact]
    public async Task ErrorsMapToStatesAndKeepLastSample()
    {
        var reader = new FakeReader();
        var center = new MonitorCenter(reader);
        var s = Ssh("a");
        var live = new HashSet<Guid> { s.Id };
        var observed = new List<MonitorObservation?>();
        center.Observed += (_, o, _) => { lock (observed) observed.Add(o); };
        center.Tick([s], live, T0);
        await center.Drain();
        reader.Handler = (_, _) => throw new MonitorException(MonitorErrorKind.TimedOut);
        center.Tick([s], live, T0.AddSeconds(5));
        await center.Drain();
        Assert.Equal(MonitorStateKind.Offline, center.State(s.Id).Kind);
        Assert.NotNull(center.History(s.Id)?.Latest);
        reader.Handler = (_, _) => throw new MonitorException(MonitorErrorKind.BadOutput, "falta cpu");
        center.Tick([s], live, T0.AddSeconds(10));
        await center.Drain();
        Assert.Equal(MonitorState.Error("falta cpu"), center.State(s.Id));
        reader.Handler = (_, _) => throw new HostKeyUnconfirmedException();
        center.Tick([s], live, T0.AddSeconds(15));
        await center.Drain();
        Assert.Equal("Confirma la huella abriendo una terminal", center.State(s.Id).Message);
        Assert.IsType<MonitorObservation.Sample>(observed[0]);
        Assert.IsType<MonitorObservation.Unreachable>(observed[1]);
        Assert.Null(observed[2]);
        Assert.Null(observed[3]);
    }

    [Fact]
    public async Task ClosedTerminalTurnsLiveIntoOffline()
    {
        var center = new MonitorCenter(new FakeReader());
        var s = Ssh("a");
        center.Tick([s], new HashSet<Guid> { s.Id }, T0);
        await center.Drain();
        center.Tick([s], new HashSet<Guid>(), T0.AddSeconds(5));
        Assert.Equal(MonitorStateKind.Offline, center.State(s.Id).Kind);
    }

    [Fact]
    public async Task WatchConnectionIsReleasedWhenUnwatchedEditedDeletedOrStopped()
    {
        var reader = new FakeReader();
        var center = new MonitorCenter(reader);
        Server a = Ssh("a", watch: true), b = Ssh("b", watch: true), c = Ssh("c", watch: true), d = Ssh("d", watch: true);
        var none = new HashSet<Guid>();
        center.Tick([a, b, c, d], none, T0);
        await center.Drain();
        center.Tick([a with { Watch = false }, b with { Host = "192.0.2.99" }, d], none, T0.AddSeconds(1));
        Assert.Equal(new[] { a.Id, b.Id, c.Id }.Order(), reader.Released.Order());
        center.Stop();
        Assert.Contains(d.Id, reader.Released);
    }

    [Fact]
    public async Task PeekReadsEvery5SecondsWithOwnConnection()
    {
        var reader = new FakeReader();
        var center = new MonitorCenter(reader);
        var s = Ssh("a");
        center.SetPeek(s.Id, true);
        var none = new HashSet<Guid>();
        foreach (var t in new[] { 0, 1, 5, 10 })
        {
            center.Tick([s], none, T0.AddSeconds(t));
            await center.Drain();
        }
        Assert.Equal(3, reader.Calls.Count); // 0, 5 y 10
        Assert.All(reader.Calls, c => Assert.True(c.Watch)); // conexión propia, sin terminal
        Assert.Equal(MonitorStateKind.Live, center.State(s.Id).Kind);
    }

    [Fact]
    public async Task PeekOffReleasesConnectionAndGoesOffline()
    {
        var reader = new FakeReader();
        var center = new MonitorCenter(reader);
        var s = Ssh("a");
        center.SetPeek(s.Id, true);
        center.Tick([s], new HashSet<Guid>(), T0);
        await center.Drain();
        center.SetPeek(s.Id, false);
        center.Tick([s], new HashSet<Guid>(), T0.AddSeconds(1));
        Assert.Contains(s.Id, reader.Released);
        Assert.Equal(MonitorStateKind.Offline, center.State(s.Id).Kind);
    }

    [Fact]
    public async Task PeekOffOnWatchedKeepsConnectionAndBackTo60Seconds()
    {
        var reader = new FakeReader();
        var center = new MonitorCenter(reader);
        var s = Ssh("a", watch: true);
        center.SetPeek(s.Id, true);
        center.Tick([s], new HashSet<Guid>(), T0);
        await center.Drain();
        center.SetPeek(s.Id, false);
        center.Tick([s], new HashSet<Guid>(), T0.AddSeconds(5));
        await center.Drain();
        Assert.Empty(reader.Released);
        Assert.Single(reader.Calls); // a los 5 s ya no lee: vuelve a 60 s
        center.Tick([s], new HashSet<Guid>(), T0.AddSeconds(60));
        await center.Drain();
        Assert.Equal(2, reader.Calls.Count);
    }

    [Fact]
    public async Task PeekTurnsItselfOffWhenItCannotConnect()
    {
        var reader = new FakeReader { Handler = (_, _) => throw new MonitorException(MonitorErrorKind.NoConnection) };
        var center = new MonitorCenter(reader);
        Server a = Ssh("a"), b = Ssh("b");
        var changed = new List<Guid>();
        center.PeekChanged += id => { lock (changed) changed.Add(id); };
        center.SetPeek(a.Id, true);
        center.Tick([a], new HashSet<Guid>(), T0);
        await center.Drain();
        Assert.False(center.IsPeeking(a.Id));
        Assert.Equal(MonitorStateKind.Offline, center.State(a.Id).Kind);
        Assert.Equal([a.Id, a.Id], changed);

        reader.Handler = (_, _) => throw new HostKeyUnconfirmedException();
        center.SetPeek(b.Id, true);
        center.Tick([b], new HashSet<Guid>(), T0);
        await center.Drain();
        Assert.False(center.IsPeeking(b.Id));
        Assert.Equal("Confirma la huella abriendo una terminal", center.State(b.Id).Message);
    }

    [Fact]
    public void PeekOfDeletedOrNoSshServerIsRemovedAndStopClearsAll()
    {
        var center = new MonitorCenter(new FakeReader());
        Server a = Ssh("a"), b = Ssh("b"), c = Ssh("c");
        center.SetPeek(a.Id, true);
        center.SetPeek(b.Id, true);
        center.SetPeek(c.Id, true);
        center.Tick([b with { Ssh = null }, c], new HashSet<Guid>(), T0);
        Assert.Equal([c.Id], center.Peeking);
        center.Stop();
        Assert.Empty(center.Peeking);
    }

    [Fact]
    public async Task ReportsWrongSavedOs()
    {
        var reader = new FakeReader { Handler = (_, _) => Task.FromResult(new MonitorReading(MonitorParseTests.Sample(1), ServerOS.Windows)) };
        var center = new MonitorCenter(reader);
        var s = Ssh("a");
        ServerOS? fixedTo = null;
        center.OsMismatch += (_, os) => fixedTo = os;
        center.Tick([s], new HashSet<Guid> { s.Id }, T0);
        await center.Drain();
        Assert.Equal(ServerOS.Windows, fixedTo);
    }
}
