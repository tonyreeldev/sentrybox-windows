using System.Globalization;

namespace SentryBox.Core.Monitor;

/// <summary>Filtros de la sección «En línea» de Inicio.</summary>
public enum FleetFilter { All, Alerts, Windows, Linux }

/// <summary>Algo que revisar en un servidor que sí responde: uso alto o latencia alta.</summary>
public sealed record FleetIssue(string Text, MetricLevel Level);

/// <summary>Cálculos del panel de Inicio (los de Fleet.swift de la Mac), separados de la vista para probarlos.</summary>
public static class Fleet
{
    /// <summary>Latencia a partir de la cual se avisa, y a partir de la cual es crítica.</summary>
    public const int SlowMs = 100;
    public const int CriticalMs = 120;

    /// <summary>Avisos en el orden en que se muestran: latencia, disco, RAM, CPU. Sin muestra, solo la latencia.</summary>
    public static IReadOnlyList<FleetIssue> Issues(MonitorSample? sample, int? latencyMs)
    {
        var list = new List<FleetIssue>();
        if (latencyMs is { } ms && ms >= SlowMs)
            list.Add(new FleetIssue($"{ms} ms", ms >= CriticalMs ? MetricLevel.Critical : MetricLevel.Warning));
        if (sample is null) return list;
        foreach (var (label, value) in new (string, double?)[] { ("DISCO", sample.FullestDisk?.Percent), ("RAM", sample.MemPercent), ("CPU", sample.CpuPercent) })
        {
            if (value is not { } v) continue;
            var level = MetricLevels.Of(v);
            if (level != MetricLevel.Normal) list.Add(new FleetIssue($"{label} {(long)Math.Round(v, MidpointRounding.AwayFromZero)}%", level));
        }
        return list;
    }

    /// <summary>El aviso más grave (normal si no hay ninguno).</summary>
    public static MetricLevel Level(IReadOnlyList<FleetIssue> issues) =>
        issues.Any(i => i.Level == MetricLevel.Critical) ? MetricLevel.Critical
        : issues.Any(i => i.Level == MetricLevel.Warning) ? MetricLevel.Warning
        : MetricLevel.Normal;

    public static bool Matches(Server server, FleetFilter filter, IReadOnlyList<FleetIssue> issues) => filter switch
    {
        FleetFilter.Alerts => issues.Count > 0,
        FleetFilter.Windows => server.Os == ServerOS.Windows,
        FleetFilter.Linux => server.Os == ServerOS.Linux,
        _ => true,
    };

    /// <summary>Mayor uso de CPU, RAM o disco (para ordenar por prioridad); -1 sin datos.</summary>
    public static double PeakUsage(MonitorSample? s) =>
        s is null ? -1 : Math.Max(s.CpuPercent, Math.Max(s.MemPercent, s.FullestDisk?.Percent ?? 0));

    /// <summary>
    /// Servidores en línea, filtrados y por prioridad: críticos, avisos, normales con datos (más uso primero),
    /// sin datos; luego por nombre. <paramref name="sample"/> debe dar solo muestras frescas.
    /// </summary>
    public static IReadOnlyList<Server> Entries(IEnumerable<Server> servers, Func<Server, ServerStatus> status,
        Func<Server, MonitorSample?> sample, FleetFilter filter)
    {
        var rows = servers
            .Select(s => (Server: s, Status: status(s)))
            .Where(r => r.Status.IsOnline)
            .Select(r =>
            {
                var smp = sample(r.Server);
                return (r.Server, Issues: Issues(smp, r.Status.LatencyMs), Sample: smp);
            })
            .Where(r => Matches(r.Server, filter, r.Issues));
        static int Rank(MetricLevel level, MonitorSample? s) => level switch
        {
            MetricLevel.Critical => 0,
            MetricLevel.Warning => 1,
            _ => s is null ? 3 : 2,
        };
        return [.. rows
            .OrderBy(r => Rank(Level(r.Issues), r.Sample))
            // Dentro de cada nivel, por nombre (no por uso: cambia en cada lectura y las tarjetas saltarían de sitio).
            .ThenBy(r => r.Server.Name, StringComparer.Create(CultureInfo.GetCultureInfo("es-ES"), ignoreCase: true))
            .Select(r => r.Server)];
    }

    /// <summary>«95,8 % operativo» (sin decimal si es entero).</summary>
    public static string Operational(int online, int total)
    {
        if (total <= 0) return "—";
        var pct = (double)online / total * 100;
        var rounded = Math.Round(pct, 1, MidpointRounding.AwayFromZero);
        var text = rounded == Math.Round(rounded) ? ((long)rounded).ToString(CultureInfo.InvariantCulture)
            : rounded.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',');
        return $"{text} % operativo";
    }

    /// <summary>«hace 12 s», «hace 14 min», «hace 3 h».</summary>
    public static string Ago(DateTimeOffset date, DateTimeOffset now) => MonitorFormat.Age(date, now);
}

public enum BadgeTone { Danger, Warning, Neutral, Muted }

/// <summary>Etiqueta de la derecha en la lista lateral.</summary>
public sealed record SidebarBadge(string Text, BadgeTone Tone)
{
    /// <summary>
    /// Sin respuesta → «Sin señal»; con avisos → el más grave («Disco 94%», «133 ms»); SSH cuyo monitor falló →
    /// «Sin monitor»; si no, la latencia; mientras se comprueba, «…».
    /// </summary>
    public static SidebarBadge Of(ServerStatus status, IReadOnlyList<FleetIssue> issues, bool monitorFailed)
    {
        switch (status.Kind)
        {
            case StatusKind.Offline: return new("Sin señal", BadgeTone.Danger);
            case StatusKind.Checking: return new("…", BadgeTone.Muted);
        }
        if ((issues.FirstOrDefault(i => i.Level == MetricLevel.Critical) ?? issues.FirstOrDefault()) is { } worst)
            return new(CapitalizeFirstWord(worst.Text), worst.Level == MetricLevel.Critical ? BadgeTone.Danger : BadgeTone.Warning);
        if (monitorFailed) return new("Sin monitor", BadgeTone.Muted);
        return new(status.LatencyMs is { } ms ? $"{ms} ms" : "En línea", BadgeTone.Neutral);
    }

    /// <summary>«DISCO 94%» → «Disco 94%».</summary>
    internal static string CapitalizeFirstWord(string text)
    {
        var space = text.IndexOf(' ');
        if (space <= 0) return text;
        var word = text[..space];
        if (!word.All(char.IsUpper)) return text;
        return word[0] + word[1..].ToLowerInvariant() + text[space..];
    }
}
