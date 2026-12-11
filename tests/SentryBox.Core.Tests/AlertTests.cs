using System.Globalization;
using SentryBox.Core.Monitor;

namespace SentryBox.Core.Tests;

/// <summary>Los casos de AlertEngineTests, AlertTextTests y AlertCenterTests de la Mac.</summary>
public class AlertEngineTests
{
    private const long Gb = 1_073_741_824;
    internal static DateTimeOffset T(double s) => DateTimeOffset.FromUnixTimeSeconds(5_000_000).AddSeconds(s);

    internal static MonitorObservation Sample(double cpu = 10, double ram = 10, double disk = 10, string mount = "/data")
    {
        const long total = 100 * Gb;
        return new MonitorObservation.Sample(new MonitorSample(DateTimeOffset.Now, cpu, 4, 100, (long)ram, null,
            [new DiskUsage(mount, total, (long)(total * disk / 100))], null, 60, "Linux", [], false));
    }

    private static readonly MonitorObservation Unreachable = new MonitorObservation.Unreachable();

    private static List<string> Kinds(IEnumerable<AlertEvent> e) =>
        [.. e.Select(x => (x is AlertEvent.Started ? "+" : "-") + x.Kind.ToString().ToLowerInvariant())];

    [Fact]
    public void DiskStartsAbove90EndsAt85()
    {
        var e = new AlertEngine();
        Assert.Equal(["+disk"], Kinds(e.Observe(Sample(disk: 91), T(0))));
        Assert.Equal("/data al 91 % (9 GB libres)", e.Active[AlertKind.Disk].Detail);
        Assert.Empty(e.Observe(Sample(disk: 88), T(60)));
        Assert.Equal([new AlertEvent.Resolved(AlertKind.Disk, "/data al 85 %")], e.Observe(Sample(disk: 85), T(120)));
        Assert.False(e.Active.ContainsKey(AlertKind.Disk));
    }

    [Fact]
    public void CpuNeedsFiveMinutesAndResolvesAt80()
    {
        var e = new AlertEngine();
        for (var s = 0; s <= 240; s += 60) Assert.Empty(e.Observe(Sample(cpu: 95), T(s)));
        Assert.Equal(["+cpu"], Kinds(e.Observe(Sample(cpu: 95), T(300))));
        Assert.Equal(T(0), e.Active[AlertKind.Cpu].Since);
        Assert.Equal("95 %", e.Active[AlertKind.Cpu].Detail);
        Assert.Empty(e.Observe(Sample(cpu: 85), T(360)));
        Assert.Equal([new AlertEvent.Resolved(AlertKind.Cpu, "80 %")], e.Observe(Sample(cpu: 80), T(420)));
    }

    [Fact]
    public void SingleSpikeDoesNotAlert()
    {
        var e = new AlertEngine();
        var all = new List<AlertEvent>();
        double[] values = [10, 99, 10, 99, 10, 99, 10];
        for (var i = 0; i < values.Length; i++) all.AddRange(e.Observe(Sample(cpu: values[i]), T(i * 60)));
        Assert.Empty(all);
    }

    [Fact]
    public void RamSameAsCpu()
    {
        var e = new AlertEngine();
        for (var s = 0; s <= 240; s += 60) Assert.Empty(e.Observe(Sample(ram: 93), T(s)));
        Assert.Equal(["+ram"], Kinds(e.Observe(Sample(ram: 93), T(300))));
        Assert.Equal(["-ram"], Kinds(e.Observe(Sample(ram: 70), T(360))));
    }

    [Fact]
    public void UnreachableAfterThreeMinutes()
    {
        var e = new AlertEngine();
        foreach (var s in new[] { 0, 60, 120 }) Assert.Empty(e.Observe(Unreachable, T(s)));
        Assert.Equal(["+unreachable"], Kinds(e.Observe(Unreachable, T(180))));
        Assert.Equal(T(0), e.Active[AlertKind.Unreachable].Since);
        Assert.Equal(["-unreachable"], Kinds(e.Observe(Sample(), T(240))));
    }

    [Fact]
    public void SleepGapDoesNotFakeSustained()
    {
        var e = new AlertEngine();
        Assert.Empty(e.Observe(Sample(cpu: 95), T(0)));
        Assert.Empty(e.Observe(Sample(cpu: 95), T(7200)));
        var u = new AlertEngine();
        Assert.Empty(u.Observe(Unreachable, T(0)));
        Assert.Empty(u.Observe(Unreachable, T(7200)));
    }

    [Fact]
    public void FlappingIsRateLimitedAndRenotifiesAfter30Min()
    {
        var e = new AlertEngine();
        var notified = 0;
        for (var i = 0; i < 20; i++)
            foreach (var ev in e.Observe(Sample(disk: i % 2 == 0 ? 91 : 84), T(i * 60)))
                if (e.Notifiable(ev, T(i * 60))) notified++;
        Assert.Equal(2, notified);

        var f = new AlertEngine();
        notified = 0;
        foreach (var (s, d) in new[] { (0.0, 91.0), (60, 84), (2000, 91) })
            foreach (var ev in f.Observe(Sample(disk: d), T(s)))
                if (f.Notifiable(ev, T(s))) notified++;
        Assert.Equal(3, notified);
    }

    [Fact]
    public void OneEventPerEpisode()
    {
        var e = new AlertEngine();
        var all = new List<AlertEvent>();
        for (var i = 0; i < 10; i++) all.AddRange(e.Observe(Sample(disk: 95), T(i * 60)));
        Assert.Equal(["+disk"], Kinds(all));
    }

    [Fact]
    public void Texts()
    {
        var now = T(0);
        ActiveAlert A(AlertKind k, string d, DateTimeOffset? since = null) => new(k, since ?? now, d);
        Assert.Equal("Disco /data al 94 % (12 GB libres)", AlertText.Body(new AlertEvent.Started(AlertKind.Disk, A(AlertKind.Disk, "/data al 94 % (12 GB libres)")), now));
        Assert.Equal("CPU por encima del 90 % desde hace 5 min", AlertText.Body(new AlertEvent.Started(AlertKind.Cpu, A(AlertKind.Cpu, "95 %", now.AddSeconds(-300))), now));
        Assert.Equal("RAM al 93 %", AlertText.Body(new AlertEvent.Started(AlertKind.Ram, A(AlertKind.Ram, "93 %")), now));
        var since = now.AddSeconds(-180);
        Assert.Equal($"No responde desde las {since.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}",
            AlertText.Body(new AlertEvent.Started(AlertKind.Unreachable, A(AlertKind.Unreachable, "", since)), now));
        Assert.Equal("Disco /data de nuevo al 82 %", AlertText.Body(new AlertEvent.Resolved(AlertKind.Disk, "/data al 82 %"), now));
        Assert.Equal("CPU de nuevo al 40 %", AlertText.Body(new AlertEvent.Resolved(AlertKind.Cpu, "40 %"), now));
        Assert.Equal("Vuelve a responder", AlertText.Body(new AlertEvent.Resolved(AlertKind.Unreachable, ""), now));
        Assert.Equal("disco /data al 94 % (12 GB libres)", AlertText.MenuLine(A(AlertKind.Disk, "/data al 94 % (12 GB libres)"), now));
        Assert.Equal("RAM al 93 %", AlertText.MenuLine(A(AlertKind.Ram, "93 %"), now));
    }
}

public class AlertCenterTests
{
    private sealed class FakeNotifier(bool permitted = true) : INotifier
    {
        public bool Permitted { get; set; } = permitted;
        public readonly List<(string Title, string Body)> Posts = [];
        public void Post(string id, string title, string body, Guid serverId) => Posts.Add((title, body));
    }

    private static Server Make(string name, bool watch) =>
        new(Guid.NewGuid(), name, "", "192.0.2.2", ServerOS.Linux, new SshAccess(22, "u", new SshAuth.Agent()), Watch: watch);

    private readonly Server _watched = Make("web", true);
    private readonly Server _unwatched = Make("db", false);

    private static MonitorObservation Disk(double p) => AlertEngineTests.Sample(disk: p, mount: "/");

    [Fact]
    public void NotifiesOnStartAndResolve()
    {
        var n = new FakeNotifier();
        var c = new AlertCenter(n);
        c.Handle(_watched, Disk(95), AlertEngineTests.T(0));
        Assert.Equal([("web", "Disco / al 95 % (5 GB libres)")], n.Posts);
        Assert.True(c.HasActive);
        c.Handle(_watched, Disk(95), AlertEngineTests.T(60));
        c.Handle(_watched, Disk(50), AlertEngineTests.T(120));
        Assert.Equal(["Disco / al 95 % (5 GB libres)", "Disco / de nuevo al 50 %"], n.Posts.Select(p => p.Body));
        Assert.False(c.HasActive);
    }

    [Fact]
    public void IgnoresUnwatchedSilencedDeniedAndFailedReads()
    {
        var n = new FakeNotifier();
        var c = new AlertCenter(n);
        c.Handle(_unwatched, Disk(99), AlertEngineTests.T(0));
        Assert.Empty(n.Posts);
        Assert.False(c.HasActive);
        for (var s = 0; s <= 600; s += 60) c.Handle(_watched, null, AlertEngineTests.T(s));
        Assert.False(c.HasActive);

        c.Silenced = true;
        c.Handle(_watched, Disk(99), AlertEngineTests.T(700));
        Assert.Empty(n.Posts);
        Assert.True(c.HasActive);

        var denied = new AlertCenter(new FakeNotifier(permitted: false));
        denied.Handle(_watched, Disk(99), AlertEngineTests.T(0));
        Assert.True(denied.HasActive);
        Assert.True(denied.NotificationsDisabled);
    }

    [Fact]
    public void UnwatchDropsAlertsSilentlyAndStartsOver()
    {
        var n = new FakeNotifier();
        var c = new AlertCenter(n);
        c.Handle(_watched, Disk(99), AlertEngineTests.T(0));
        c.Prune(new HashSet<Guid>());
        Assert.False(c.HasActive);
        Assert.Single(n.Posts);
        c.Handle(_watched, Disk(99), AlertEngineTests.T(60));
        Assert.True(c.HasActive);
        Assert.Equal(2, n.Posts.Count);
    }

    [Fact]
    public void RowsAndUnreachable()
    {
        var n = new FakeNotifier();
        var c = new AlertCenter(n);
        var other = Make("db", true);
        c.Handle(_watched, Disk(95), AlertEngineTests.T(0));
        c.Handle(other, Disk(95), AlertEngineTests.T(0));
        var rows = c.Rows([_watched, other]);
        Assert.Equal(2, rows.Select(r => r.Id).Distinct().Count());

        var u = new AlertCenter(n);
        n.Posts.Clear();
        foreach (var s in new[] { 0, 60, 120, 180 }) u.Handle(_watched, new MonitorObservation.Unreachable(), AlertEngineTests.T(s));
        Assert.StartsWith("No responde desde las ", Assert.Single(n.Posts).Body);
    }
}
