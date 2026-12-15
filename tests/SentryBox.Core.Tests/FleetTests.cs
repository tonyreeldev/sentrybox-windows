using SentryBox.Core.Monitor;

namespace SentryBox.Core.Tests;

public class FleetTests
{
    private static MonitorSample S(double cpu, double ram, double? disk = null) =>
        new(DateTimeOffset.Now, cpu, 4, 1000, (long)(ram * 10), null,
            disk is { } d ? [new DiskUsage("/", 1000, (long)(d * 10)), new DiskUsage("/boot", 1000, 100)] : [],
            null, 3600, "Linux", [], false);

    private static Server Srv(string name, ServerOS os = ServerOS.Linux) =>
        new(Guid.NewGuid(), name, "", "192.0.2.1", os, new SshAccess(22, "root", new SshAuth.Agent()));

    [Fact]
    public void IssuesInOrderLatencyDiskRamCpu()
    {
        var issues = Fleet.Issues(S(95, 80, 93.6), 133);
        Assert.Equal(["133 ms", "DISCO 94%", "RAM 80%", "CPU 95%"], issues.Select(i => i.Text));
        Assert.Equal([MetricLevel.Critical, MetricLevel.Critical, MetricLevel.Warning, MetricLevel.Critical], issues.Select(i => i.Level));
        Assert.Equal(MetricLevel.Critical, Fleet.Level(issues));
    }

    [Fact]
    public void LatencyLevels()
    {
        Assert.Empty(Fleet.Issues(null, 99));
        Assert.Equal(MetricLevel.Warning, Fleet.Issues(null, 100).Single().Level);
        Assert.Equal(MetricLevel.Warning, Fleet.Issues(null, 119).Single().Level);
        Assert.Equal(MetricLevel.Critical, Fleet.Issues(null, 120).Single().Level);
        Assert.Equal(MetricLevel.Normal, Fleet.Level(Fleet.Issues(S(75, 10), 20))); // 75 % justo no avisa
    }

    [Fact]
    public void FiltersAndPriorityOrder()
    {
        Server crit = Srv("zeta"), warn = Srv("beta"), busy = Srv("gamma", ServerOS.Windows), calm = Srv("alfa"),
            nodata = Srv("delta"), off = Srv("omega");
        var samples = new Dictionary<Guid, MonitorSample>
        {
            [crit.Id] = S(95, 10), [warn.Id] = S(10, 80), [busy.Id] = S(60, 10), [calm.Id] = S(5, 10),
        };
        ServerStatus Status(Server s) => s == off ? ServerStatus.Offline : ServerStatus.Online(20);
        var all = new[] { calm, nodata, busy, warn, crit, off };
        Assert.Equal(["zeta", "beta", "alfa", "gamma", "delta"], // normales por nombre, aunque gamma use más
            Fleet.Entries(all, Status, s => samples.GetValueOrDefault(s.Id), FleetFilter.All).Select(s => s.Name));
        Assert.Equal(["zeta", "beta"], Fleet.Entries(all, Status, s => samples.GetValueOrDefault(s.Id), FleetFilter.Alerts).Select(s => s.Name));
        Assert.Equal(["gamma"], Fleet.Entries(all, Status, s => samples.GetValueOrDefault(s.Id), FleetFilter.Windows).Select(s => s.Name));
        Assert.Equal(4, Fleet.Entries(all, Status, s => samples.GetValueOrDefault(s.Id), FleetFilter.Linux).Count);
    }

    [Fact]
    public void OperationalAndAgo()
    {
        Assert.Equal("95,8 % operativo", Fleet.Operational(23, 24));
        Assert.Equal("100 % operativo", Fleet.Operational(24, 24));
        Assert.Equal("0 % operativo", Fleet.Operational(0, 3));
        Assert.Equal("—", Fleet.Operational(0, 0));
        var now = DateTimeOffset.Now;
        Assert.Equal("hace 12 s", Fleet.Ago(now.AddSeconds(-12), now));
        Assert.Equal("hace 14 min", Fleet.Ago(now.AddMinutes(-14), now));
        Assert.Equal("hace 3 h", Fleet.Ago(now.AddHours(-3), now));
    }

    [Fact]
    public void SidebarBadgeRules()
    {
        Assert.Equal(new SidebarBadge("Sin señal", BadgeTone.Danger), SidebarBadge.Of(ServerStatus.Offline, [], false));
        Assert.Equal(new SidebarBadge("…", BadgeTone.Muted), SidebarBadge.Of(ServerStatus.Checking, [], false));
        var issues = Fleet.Issues(S(80, 10, 94), 105);
        Assert.Equal(new SidebarBadge("Disco 94%", BadgeTone.Danger), SidebarBadge.Of(ServerStatus.Online(105), issues, false));
        Assert.Equal(new SidebarBadge("105 ms", BadgeTone.Warning), SidebarBadge.Of(ServerStatus.Online(105), Fleet.Issues(null, 105), false));
        Assert.Equal(new SidebarBadge("Ram 83%", BadgeTone.Warning), SidebarBadge.Of(ServerStatus.Online(5), Fleet.Issues(S(1, 83), 5), true));
        Assert.Equal(new SidebarBadge("Sin monitor", BadgeTone.Muted), SidebarBadge.Of(ServerStatus.Online(5), [], true));
        Assert.Equal(new SidebarBadge("24 ms", BadgeTone.Neutral), SidebarBadge.Of(ServerStatus.Online(24), [], false));
        Assert.Equal(new SidebarBadge("En línea", BadgeTone.Neutral), SidebarBadge.Of(ServerStatus.Online(null), [], false));
    }
}
