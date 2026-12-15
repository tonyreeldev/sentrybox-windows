using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SentryBox.Core.Monitor;

public sealed record DiskUsage(string Name, long Total, long Used)
{
    public double Percent => Total > 0 ? (double)Used / Total * 100 : 0;
    public long Free => Math.Max(0, Total - Used);

    /// <summary>
    /// Por debajo de 1 GiB es una partición de sistema (en un QNAP /mnt/ext, /mnt/HDA_ROOT, /mnt/boot_config):
    /// casi siempre llena y sin cambios, así que no cuenta para el «disco más lleno» si hay volúmenes grandes.
    /// </summary>
    public const long SystemPartitionLimit = 1L << 30;

    public bool IsSystemPartition => Total < SystemPartitionLimit;
}

public sealed record ProcessUsage(int Pid, string Name, double CpuPercent, long Memory);

/// <summary>Una lectura del monitor de un servidor.</summary>
public sealed record MonitorSample(
    DateTimeOffset Date, double CpuPercent, int Cores, long MemTotal, long MemUsed, double? SwapPercent,
    IReadOnlyList<DiskUsage> Disks, IReadOnlyList<double>? Load, double Uptime, string System,
    IReadOnlyList<ProcessUsage> Processes, bool ProcessesApproximate)
{
    public double MemPercent => MemTotal > 0 ? (double)MemUsed / MemTotal * 100 : 0;
    /// <summary>El volumen más lleno; las particiones de sistema pequeñas solo cuentan si no hay otro.</summary>
    public DiskUsage? FullestDisk =>
        Disks.Where(d => !d.IsSystemPartition).MaxBy(d => d.Percent) ?? Disks.MaxBy(d => d.Percent);

    /// <summary>Los discos para mostrar: primero los volúmenes, al final las particiones de sistema pequeñas.</summary>
    public IEnumerable<DiskUsage> DisksForDisplay => Disks.Where(d => !d.IsSystemPartition).Concat(Disks.Where(d => d.IsSystemPartition));
}

public enum MonitorErrorKind { NoConnection, TimedOut, Failed, BadOutput }

public sealed class MonitorException(MonitorErrorKind kind, string message = "") : Exception(message)
{
    public MonitorErrorKind Kind { get; } = kind;
}

internal static class MonitorNumber
{
    /// <summary>Número que acepta coma decimal por si el servidor no respetó LC_ALL=C.</summary>
    public static double? Parse(ReadOnlySpan<char> s) =>
        double.TryParse(s.Trim().ToString().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
}

/// <summary>Lectura del monitor en Linux: un script sh de solo lectura que imprime «clave=valor» por línea.</summary>
public static class LinuxMonitor
{
    public static MonitorSample Parse(string output, DateTimeOffset now)
    {
        var values = new Dictionary<string, string>();
        var disks = new List<DiskUsage>();
        var procs = new List<ProcessUsage>();
        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.TrimEnd('\r');
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            string key = line[..eq], value = line[(eq + 1)..];
            switch (key)
            {
                case "disk":
                {
                    // total, usado, disponible, montaje. Como df: % = usado / (usado + disponible) (descuenta lo reservado).
                    var f = value.Split('\t', 4);
                    if (f.Length != 4 || MonitorNumber.Parse(f[0]) is null || MonitorNumber.Parse(f[1]) is not { } u ||
                        MonitorNumber.Parse(f[2]) is not { } a || disks.Any(d => d.Name == f[3])) continue;
                    // /sys y /proc son sistemas virtuales (en un QNAP cgroup_root en /sys/fs/cgroup), no discos.
                    if (f[3].StartsWith("/sys/", StringComparison.Ordinal) || f[3].StartsWith("/proc/", StringComparison.Ordinal)) continue;
                    var disk = new DiskUsage(f[3], (long)(u + a) * 1024, (long)u * 1024);
                    // Un montaje dentro de otro con el mismo tamaño y uso es el mismo volumen visto otra vez
                    // (en un QNAP hds_graphic u overlay dentro de /share/CACHEDEV1_DATA): se cuenta una vez.
                    if (disks.Any(d => d.Total == disk.Total && d.Used == disk.Used &&
                                       disk.Name.StartsWith(d.Name.TrimEnd('/') + "/", StringComparison.Ordinal))) continue;
                    disks.Add(disk);
                    break;
                }
                case "proc":
                {
                    var f = value.Split('\t', 4);
                    if (f.Length != 4 || !int.TryParse(f[0].Trim(), out var pid) || MonitorNumber.Parse(f[1]) is not { } cpu ||
                        MonitorNumber.Parse(f[2]) is not { } rss) continue;
                    procs.Add(new ProcessUsage(pid, f[3], cpu, (long)rss * 1024));
                    break;
                }
                default:
                    values[key] = value;
                    break;
            }
        }
        double Num(string k) => values.TryGetValue(k, out var v) && MonitorNumber.Parse(v) is { } d
            ? d : throw new MonitorException(MonitorErrorKind.BadOutput, $"falta {k}");
        double? Opt(string k) => values.TryGetValue(k, out var v) ? MonitorNumber.Parse(v) : null;

        var total = (long)Num("mem_total_kb") * 1024;
        var available = (long)Num("mem_available_kb") * 1024;
        var swapTotal = Opt("swap_total_kb") ?? 0;
        var swapFree = Opt("swap_free_kb") ?? 0;
        var load = values.TryGetValue("load", out var l)
            ? l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => MonitorNumber.Parse(x)).OfType<double>().ToList()
            : null;
        var os = values.GetValueOrDefault("os") ?? "Linux";
        var kernel = values.GetValueOrDefault("kernel") ?? "";
        return new MonitorSample(
            now, Math.Clamp(Num("cpu"), 0, 100), (int)(Opt("cores") ?? 0), total, Math.Max(0, total - available),
            swapTotal > 0 ? (swapTotal - swapFree) / swapTotal * 100 : null,
            disks, load?.Count == 3 ? load : null, Opt("uptime") ?? 0,
            kernel.Length == 0 ? os : $"{os} ({kernel})",
            [.. procs.OrderByDescending(p => p.CpuPercent).Take(10)],
            values.GetValueOrDefault("procsource") == "ps");
    }
}

/// <summary>Lectura del monitor en Windows: PowerShell 4+ codificado en base64, salida JSON.</summary>
public static class WindowsMonitor
{
    /// <summary>Funciona con cmd o PowerShell como shell por defecto del OpenSSH de Windows.</summary>
    public static string RemoteCommand =>
        "powershell -NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(MonitorScripts.Windows));

    /// <summary>Lista JSON que PowerShell puede dar como arreglo, objeto suelto o {"value":[…]}.</summary>
    private static IEnumerable<JsonElement> List(JsonElement? e) => e switch
    {
        { ValueKind: JsonValueKind.Array } a => a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object),
        { ValueKind: JsonValueKind.Object } o when o.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array =>
            v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object),
        { ValueKind: JsonValueKind.Object } o => [o],
        _ => [],
    };

    private static double? Number(JsonElement? e) => e switch
    {
        { ValueKind: JsonValueKind.Number } n => n.GetDouble(),
        { ValueKind: JsonValueKind.String } s => MonitorNumber.Parse(s.GetString()),
        _ => null,
    };

    private static JsonElement? Get(JsonElement o, string k) => o.TryGetProperty(k, out var v) ? v : null;
    private static string? Str(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static MonitorSample Parse(string output, DateTimeOffset now)
    {
        int start = output.IndexOf('{'), end = output.LastIndexOf('}');
        JsonElement json;
        try
        {
            if (start < 0 || end <= start) throw new JsonException();
            json = JsonDocument.Parse(output[start..(end + 1)]).RootElement;
        }
        catch (JsonException) { throw new MonitorException(MonitorErrorKind.BadOutput, "la salida de PowerShell no es JSON"); }

        double Req(string k) => Number(Get(json, k)) ?? throw new MonitorException(MonitorErrorKind.BadOutput, $"falta {k}");
        var total = (long)Req("memTotalKB") * 1024;
        var free = (long)Req("memFreeKB") * 1024;
        var disks = List(Get(json, "disks")).Select(d =>
            Str(d, "name") is { } name && Number(Get(d, "total")) is { } t && Number(Get(d, "free")) is { } f && t > 0
                ? new DiskUsage(name, (long)t, (long)(t - f)) : null).OfType<DiskUsage>().ToList();
        var procs = List(Get(json, "procs")).Select(p =>
            Number(Get(p, "pid")) is { } pid && Str(p, "name") is { } name
                ? new ProcessUsage((int)pid, name, Number(Get(p, "cpu")) ?? 0, (long)(Number(Get(p, "mem")) ?? 0)) : null)
            .OfType<ProcessUsage>();
        return new MonitorSample(
            now, Math.Clamp(Req("cpu"), 0, 100), (int)(Number(Get(json, "cores")) ?? 0), total, Math.Max(0, total - free),
            null, disks, null, Number(Get(json, "uptimeSec")) ?? 0, Str(json, "os") ?? "Windows",
            [.. procs.OrderByDescending(p => p.CpuPercent).Take(10)], false);
    }
}

/// <summary>Últimos 10 minutos de muestras de un servidor (en memoria).</summary>
public sealed class MonitorHistory
{
    public const int Capacity = 120;
    // Las lecturas llegan en segundo plano y la interfaz las lee a la vez: se cambia la copia entera (nunca se modifica).
    private MonitorSample[] _samples = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<MonitorSample> Samples => Volatile.Read(ref _samples);
    public MonitorSample? Latest => Volatile.Read(ref _samples) is { Length: > 0 } a ? a[^1] : null;

    public void Append(MonitorSample s)
    {
        lock (_gate)
        {
            var current = _samples;
            var skip = Math.Max(0, current.Length + 1 - Capacity);
            Volatile.Write(ref _samples, [.. current.Skip(skip), s]);
        }
    }

    /// <summary>Las n más recientes, de la más antigua a la más nueva.</summary>
    public IReadOnlyList<MonitorSample> Recent(int n)
    {
        var a = Volatile.Read(ref _samples);
        return a[Math.Max(0, a.Length - n)..];
    }
}

public enum MetricLevel { Normal, Warning, Critical }

public static class MetricLevels
{
    /// <summary>&gt; 75 % aviso, &gt; 90 % crítico.</summary>
    public static MetricLevel Of(double percent) => percent > 90 ? MetricLevel.Critical : percent > 75 ? MetricLevel.Warning : MetricLevel.Normal;
}

/// <summary>Textos del monitor (unidades binarias, como free -h, df -h y Windows).</summary>
public static class MonitorFormat
{
    public static string Uptime(double t)
    {
        var total = (long)t;
        long d = total / 86400, h = total % 86400 / 3600, m = total % 3600 / 60;
        if (d > 0) return $"{d}d {h}h";
        if (h > 0) return $"{h}h {m}m";
        return $"{m}m";
    }

    /// <summary>Igual que Uptime pero con espacios («14 d 6 h») para frases.</summary>
    public static string UptimeLong(double t) => Uptime(t).Replace("d", " d").Replace("h", " h").Replace("m", " min");

    internal static string Decimal(double v)
    {
        if (v >= 10) return ((long)Math.Round(v, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
        var r = Math.Round(v * 10, MidpointRounding.AwayFromZero) / 10;
        return r == Math.Round(r) ? ((long)r).ToString(CultureInfo.InvariantCulture) : r.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',');
    }

    public static string Bytes(long b)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = b;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{Decimal(v)} {units[i]}";
    }

    private static string Gigabytes(long b) => Decimal(b / 1_073_741_824.0);

    public static string Percent(double p) => $"{(long)Math.Round(p, MidpointRounding.AwayFromZero)} %";

    public static string Summary(MonitorSample s)
    {
        var parts = new List<string>
        {
            $"CPU {Percent(s.CpuPercent)}",
            $"RAM {Percent(s.MemPercent)} ({Gigabytes(s.MemUsed)}/{Gigabytes(s.MemTotal)} GB)",
        };
        if (s.FullestDisk is { } d) parts.Add($"Disco {d.Name} {Percent(d.Percent)} ({Bytes(d.Free)} libres)");
        parts.Add($"encendido {UptimeLong(s.Uptime)}");
        return string.Join(" · ", parts);
    }

    public static string Age(DateTimeOffset since, DateTimeOffset now)
    {
        var s = Math.Max(0, (long)(now - since).TotalSeconds);
        if (s < 60) return $"hace {s} s";
        if (s < 3600) return $"hace {s / 60} min";
        return $"hace {s / 3600} h";
    }
}
