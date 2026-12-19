using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UltraDES;

namespace PlanningDES.Simulation;

/// <summary>A candidate with its measurements, timed replay and optional validation diagnostics.</summary>
public sealed record ComparisonEntry(string Name, ScheduleMetrics Metrics, SimulationTrace Trace, ValidationResult? Validation);

/// <summary>Ranks candidate sequences and identifies the makespan/energy Pareto frontier.</summary>
public static class SequenceComparator
{
    /// <summary>Returns candidates in ascending makespan order. Invalid candidates retain their executable
    /// prefix for diagnostics but do not set the baseline when a valid candidate is available.</summary>
    public static IReadOnlyList<ComparisonEntry> Compare(ISchedulingProblem problem,
        IEnumerable<(string Name, IEnumerable<AbstractEvent> Sequence, double? ComputationTimeMs)> candidates,
        int? products = null, bool validate = true)
    {
        var entries = new List<ComparisonEntry>();
        foreach (var (name, sequence, milliseconds) in candidates)
        {
            var events = sequence.ToArray();
            var result = validate ? SequenceValidator.Validate(problem, events, products, checkTiming: true) : null;
            int length = result?.ProcessedEvents ?? events.Length;
            var timing = result?.Violations.FirstOrDefault(v => v.Kind == ValidationViolationKind.TimingViolation);
            if (timing is not null) length = Math.Min(length, timing.StepIndex);
            var trace = TimedSequenceSimulator.Simulate(problem, events.Take(length));
            var metrics = ScheduleMetricsCalculator.Compute(name, trace, result, milliseconds);
            entries.Add(new ComparisonEntry(name, metrics, trace, result));
        }
        if (entries.Count == 0) return entries;
        var eligible = entries.Where(entry => entry.Metrics.IsValid != false).ToList();
        if (eligible.Count == 0) eligible = entries;
        double best = eligible.Min(entry => entry.Metrics.Makespan);
        return entries.OrderBy(entry => entry.Metrics.Makespan).Select(entry =>
        {
            var m = entry.Metrics;
            double gap = m.Makespan == best ? 0 : best == 0 ? double.PositiveInfinity : (m.Makespan - best) / best * 100;
            bool pareto = (m.IsValid != false || eligible == entries) && !eligible.Any(other =>
                other.Metrics.Makespan <= m.Makespan && other.Metrics.TotalEnergy <= m.TotalEnergy &&
                (other.Metrics.Makespan < m.Makespan || other.Metrics.TotalEnergy < m.TotalEnergy));
            return entry with { Metrics = m with { RelativeMakespanGapPercent = gap, IsParetoOptimal = pareto } };
        }).ToList().AsReadOnly();
    }

    private static readonly string[] Headers = ["Name", "Makespan", "Gap %", "Energy", "Mean tasks", "Weighted",
        "Peak", "Utilization", "Events", "Valid", "Time (ms)", "Pareto"];

    private static string[] Cells(ComparisonEntry entry)
    {
        var m = entry.Metrics;
        static string Number(double x) => x.ToString("0.##", CultureInfo.InvariantCulture);
        return [entry.Name.ReplaceLineEndings(" "), Number(m.Makespan), Number(m.RelativeMakespanGapPercent),
            Number(m.TotalEnergy), Number(m.MeanParallelism), Number(m.TimeWeightedParallelism), Number(m.MaxParallelism),
            Number(m.AverageResourceUtilization * 100) + "%", Number(m.EventCount),
            m.IsValid switch { true => "Yes", false => "No", null => "-" },
            m.ComputationTimeMs is double ms ? Number(ms) : "-", m.IsParetoOptimal ? "Yes" : "No"];
    }

    /// <summary>Formats a Markdown table with escaped column separators in candidate names.</summary>
    public static string FormatMarkdownTable(IReadOnlyList<ComparisonEntry> entries)
    {
        var result = new StringBuilder();
        void Row(IEnumerable<string> cells) => result.Append("| ").AppendJoin(" | ", cells).AppendLine(" |");
        Row(Headers);
        Row(Headers.Select(_ => "---"));
        foreach (var entry in entries)
            Row(Cells(entry).Select(s => s.Replace("\\", "\\\\").Replace("|", "\\|")));
        return result.ToString();
    }

    /// <summary>Formats a fixed-width table for plain-text reports.</summary>
    public static string FormatAsciiTable(IReadOnlyList<ComparisonEntry> entries)
    {
        var rows = entries.Select(Cells).Prepend(Headers).ToArray();
        var widths = Headers.Select((_, i) => rows.Max(row => row[i].Length)).ToArray();
        var rule = "+" + string.Join("+", widths.Select(w => new string('-', w + 2))) + "+";
        var result = new StringBuilder().AppendLine(rule);
        foreach (var row in rows)
        {
            result.Append("| ").AppendJoin(" | ", row.Select((s, i) => s.PadRight(widths[i]))).AppendLine(" |");
            if (row == Headers) result.AppendLine(rule);
        }
        return result.AppendLine(rule).ToString();
    }
}
