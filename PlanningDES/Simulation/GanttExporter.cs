using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;

namespace PlanningDES.Simulation;

/// <summary>Exports a timed trace to portable data files and standalone schedule visualizations.</summary>
public static class GanttExporter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string[] Palette = ["#0369a1", "#0f766e", "#7e22ce", "#be123c", "#92400e", "#4338ca", "#166534"];

    /// <summary>Writes a CSV header and one invariant-culture row per completed activity.</summary>
    public static string ToCsv(SimulationTrace trace)
    {
        static string Field(string value) => value.IndexOfAny([',', '"', '\r', '\n']) < 0
            ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
        var result = new StringBuilder("Resource,Task,StartEvent,EndEvent,StartTime,EndTime,Duration,Energy\r\n");
        foreach (var a in trace.Activities)
            result.Append(Invariant, $"{Field(a.ResourceName)},{Field(a.TaskName)},{Field(a.StartEvent)},{Field(a.EndEvent)},{a.StartTime},{a.EndTime},{a.Duration},{a.Energy}\r\n");
        return result.ToString();
    }

    /// <summary>Serializes the full trace as indented JSON, representing UltraDES events by their labels.</summary>
    public static string ToJson(SimulationTrace trace) => JsonSerializer.Serialize(new
    {
        trace.ProblemName,
        Steps = trace.Steps.Select(s => new
        {
            s.Index, Event = s.Event.ToString(), s.IsControllable, s.StartTime, s.EndTime, s.DeltaTime,
            s.StateLabel, s.IsMarkedState, s.ActiveTasks, s.BusyResources, s.ActiveClocks, s.StepEnergy, s.CumulativeEnergy
        }),
        trace.Activities, trace.Makespan, trace.TotalEnergy, trace.ReachedTargetState, trace.ReachedMarkedState,
        trace.Resources
    }, JsonOptions);

    private static IEnumerable<string> Rows(SimulationTrace trace) =>
        trace.Resources.Union(trace.Activities.Select(a => a.ResourceName));

    /// <summary>Creates Mermaid source with one section per resource, treating time units as seconds.</summary>
    public static string ToMermaidGantt(SimulationTrace trace, string title = "DES Schedule Gantt")
    {
        static string Label(string value) => value.ReplaceLineEndings(" ").Replace(':', '-').Replace(';', '-')
            .Replace(',', ' ').Replace('%', ' ').Replace('#', ' ').Replace('<', '(').Replace('>', ')');
        var result = new StringBuilder("gantt\n").Append("    title ").AppendLine(Label(title))
            .AppendLine("    dateFormat YYYY-MM-DD HH:mm:ss.SSS").AppendLine("    axisFormat %H:%M:%S");
        int id = 0;
        var activities = trace.Activities.ToLookup(a => a.ResourceName);
        foreach (var resource in Rows(trace))
        {
            result.Append("    section ").AppendLine(Label(resource));
            foreach (var a in activities[resource].OrderBy(a => a.StartTime))
            {
                var start = DateTime.UnixEpoch.AddSeconds(a.StartTime);
                var ms = Math.Max(1, Math.Round(a.Duration * 1000d));
                result.AppendLine(Invariant, $"    {Label(a.TaskName)} :t{++id}, {start:yyyy-MM-dd HH:mm:ss.fff}, {ms:0}ms");
            }
        }
        return result.ToString();
    }

    private static string Escape(string value) => WebUtility.HtmlEncode(value);
    private static string Short(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";

    /// <summary>Renders an accessible SVG with a time scale, task colors, resource lanes and makespan marker.</summary>
    public static string ToSvg(SimulationTrace trace, string title = "DES Schedule Gantt", int width = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 320);
        var rows = Rows(trace).ToArray();
        var activities = trace.Activities.ToLookup(a => a.ResourceName);
        var colors = trace.Activities.Select(a => a.TaskName).Distinct().Select((name, i) => (name, i))
            .ToDictionary(pair => pair.name, pair => Palette[pair.i % Palette.Length]);
        const int top = 76, rowHeight = 42;
        int left = Math.Min(168, width / 3), span = width - left - 32;
        int bottom = top + Math.Max(1, rows.Length) * rowHeight;
        int columns = Math.Max(1, (width - 32) / 190);
        int height = bottom + 76 + 26 * ((colors.Count + columns - 1) / columns);
        double scale = trace.Makespan > 0 ? span / (double)trace.Makespan : 0;
        var svg = new StringBuilder();
        void Line(FormattableString element) => svg.AppendLine(element.ToString(Invariant));
        Line($"<svg xmlns='http://www.w3.org/2000/svg' role='img' width='{width}' height='{height}' viewBox='0 0 {width} {height}' font-family='system-ui,sans-serif' font-size='12' fill='#24364b'>");
        Line($"<title>{Escape(title)}</title><rect width='100%' height='100%' fill='white'/>");
        Line($"<text x='16' y='29' font-size='18' font-weight='bold'>{Escape(Short(title, (width - 32) / 11))}</text>");
        Line($"<text x='16' y='60'>Resource</text>");
        for (int i = 0; i < rows.Length; i++)
        {
            int y = top + i * rowHeight;
            if (i % 2 == 0) Line($"<rect x='10' y='{y}' width='{width - 20}' height='{rowHeight}' fill='#f1f5f9'/>");
            Line($"<text x='16' y='{y + 25}'><title>{Escape(rows[i])}</title>{Escape(Short(rows[i], (left - 22) / 8))}</text>");
        }
        int ticks = trace.Makespan > 0 ? Math.Clamp(span / 80, 2, 10) : 1;
        for (int i = 0; i <= ticks; i++)
        {
            double x = left + span * (double)i / ticks;
            Line($"<path d='M{x:0.##} {top}V{bottom}' stroke='#cbd5e1'/>");
            Line($"<text x='{x:0.##}' y='{bottom + 18}' text-anchor='middle'>{trace.Makespan * (double)i / ticks:0.##}</text>");
        }
        Line($"<path d='M{left} {bottom}h{span}' stroke='#64748b'/>");
        Line($"<text x='{left + span / 2}' y='{bottom + 40}' text-anchor='middle'>Time</text>");
        for (int i = 0; i < rows.Length; i++)
        {
            int y = top + i * rowHeight + 6;
            foreach (var a in activities[rows[i]])
            {
                double x = left + a.StartTime * scale, w = Math.Max(1, a.Duration * scale);
                Line($"<g><title>{Escape(a.TaskName)}: {a.StartTime} – {a.EndTime} | Energy {a.Energy:0.###}</title>");
                Line($"<rect x='{x:0.##}' y='{y}' width='{w:0.##}' height='30' rx='4' fill='{colors[a.TaskName]}'/>");
                if (w >= 32) Line($"<text x='{x + w / 2:0.##}' y='{y + 19}' text-anchor='middle' fill='white'>{Escape(Short(a.TaskName, (int)((w - 8) / 8)))}</text>");
                svg.AppendLine("</g>");
            }
        }
        double marker = left + trace.Makespan * scale;
        Line($"<path d='M{marker:0.##} {top - 8}V{bottom}' stroke='#be123c' stroke-width='2' stroke-dasharray='5 3'/>");
        Line($"<text x='{width - 32}' y='60' fill='#be123c' text-anchor='end'>Makespan: {trace.Makespan:0.###}</text>");
        int index = 0;
        foreach (var (task, color) in colors)
        {
            int x = 16 + index % columns * 190, y = bottom + 60 + index / columns * 26;
            Line($"<rect x='{x}' y='{y}' width='14' height='14' rx='3' fill='{color}'/>");
            Line($"<text x='{x + 21}' y='{y + 12}'><title>{Escape(task)}</title>{Escape(Short(task, 20))}</text>");
            index++;
        }
        return svg.AppendLine("</svg>").ToString();
    }

    /// <summary>Creates a standalone HTML report containing summary cards, the SVG and a firing table.</summary>
    public static string ToHtml(SimulationTrace trace, string title = "DES Schedule Report")
    {
        var metrics = ScheduleMetricsCalculator.Compute(trace.ProblemName, trace);
        var html = new StringBuilder();
        html.AppendLine(Invariant, $$"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{{Escape(title)}}</title>
            <style>
            body{margin:2rem auto;padding:0 1rem;max-width:1120px;background:#f1f5f9;color:#172e47;font:15px system-ui,sans-serif}
            section,article{background:white;border:1px solid #dce4ed;border-radius:10px;padding:1rem;overflow:auto}
            header{display:grid;gap:12px;grid-template-columns:repeat(auto-fit,minmax(135px,1fr));margin:1.5rem 0}
            strong{display:block;font-size:1.4rem;color:#0369a1}table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}
            th,td{text-align:left;border-bottom:1px solid #e2e8f0;padding:.6rem}th{background:#eef6fa;white-space:nowrap}
            </style></head><body>
            <h1>{{Escape(title)}}</h1>
            <p>{{Escape(trace.ProblemName)}} · Target reached: {{trace.ReachedTargetState}} · Marked: {{trace.ReachedMarkedState}}</p>
            <header>
            <article>Makespan<strong>{{metrics.Makespan:0.###}}</strong></article>
            <article>Total energy<strong>{{metrics.TotalEnergy:0.###}}</strong></article>
            <article>Events<strong>{{metrics.EventCount}}</strong></article>
            <article>Avg. utilization<strong>{{metrics.AverageResourceUtilization * 100:0.#}}%</strong></article>
            <article>Peak tasks<strong>{{metrics.MaxParallelism}}</strong></article>
            </header>
            <section>{{ToSvg(trace)}}</section>
            <h2>Event trace</h2><section><table><thead><tr><th>#</th><th>Event</th><th>Type</th>
            <th>Start</th><th>End</th><th>Δt</th><th>State</th><th>Tasks</th><th>Busy resources</th>
            <th>Energy</th><th>Cumulative</th></tr></thead><tbody>
            """);
        foreach (var s in trace.Steps)
        {
            string type = s.IsControllable ? "Controllable" : "Uncontrollable";
            string busy = Escape(string.Join(", ", s.BusyResources));
            html.AppendLine(Invariant, $"""
                <tr><td>{s.Index}</td><td>{Escape(s.Event.ToString()!)}</td><td>{type}</td>
                <td>{s.StartTime}</td><td>{s.EndTime}</td><td>{s.DeltaTime}</td><td>{Escape(s.StateLabel)}</td>
                <td>{s.ActiveTasks}</td><td>{busy}</td><td>{s.StepEnergy:0.###}</td><td>{s.CumulativeEnergy:0.###}</td></tr>
                """);
        }
        return html.AppendLine("</tbody></table></section></body></html>").ToString();
    }

    /// <summary>Creates the output directory and writes CSV, JSON, Mermaid, SVG and HTML files using the given stem.</summary>
    public static void ExportAll(SimulationTrace trace, string outputDirectory, string filePrefix = "schedule")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePrefix);
        if (Path.GetFileName(filePrefix) != filePrefix)
            throw new ArgumentException("Provide a file name without a directory.", nameof(filePrefix));
        Directory.CreateDirectory(outputDirectory);
        string stem = Path.Combine(outputDirectory, filePrefix);
        File.WriteAllText(stem + ".csv", ToCsv(trace));
        File.WriteAllText(stem + ".json", ToJson(trace));
        File.WriteAllText(stem + ".mmd", ToMermaidGantt(trace));
        File.WriteAllText(stem + ".svg", ToSvg(trace));
        File.WriteAllText(stem + ".html", ToHtml(trace));
    }
}
