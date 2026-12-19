using System.Text.Json;
using System.Xml.Linq;
using PlanningDES.Problems;
using PlanningDES.Simulation;
using UltraDES;
using static PlanningDES.Tests.Schedules;

namespace PlanningDES.Tests;

public class GanttAndComparatorTests
{
    private static SimulationTrace OneCycle()
    {
        var p = new SmallFactory();
        return TimedSequenceSimulator.Simulate(p, Events(p, FactoryCycle));
    }

    [Fact]
    public void CsvPreservesTimingsAndEscapesTaskNames()
    {
        var trace = OneCycle();
        var first = trace.Activities[0] with { TaskName = "Load, \"left\"" };
        var csv = GanttExporter.ToCsv(trace with { Activities = [first, trace.Activities[1]] });
        Assert.Equal(new[]
        {
            "Resource,Task,StartEvent,EndEvent,StartTime,EndTime,Duration,Energy",
            "M1,\"Load, \"\"left\"\"\",1,2,0,10,10,15",
            "M2,Stage 2,3,4,10,15,5,5"
        }, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void JsonIncludesActivityIntervalsAndStepSnapshots()
    {
        using var doc = JsonDocument.Parse(GanttExporter.ToJson(OneCycle()));
        var root = doc.RootElement;
        Assert.Equal(15, root.GetProperty("Makespan").GetDouble());
        Assert.Equal(20.3, root.GetProperty("TotalEnergy").GetDouble(), 8);
        Assert.True(root.GetProperty("ReachedTargetState").GetBoolean());
        var steps = root.GetProperty("Steps");
        Assert.Equal(4, steps.GetArrayLength());
        Assert.Equal("1", steps[0].GetProperty("Event").GetString());
        Assert.Equal("M1", steps[0].GetProperty("BusyResources")[0].GetString());
        var activities = root.GetProperty("Activities");
        Assert.Equal(2, activities.GetArrayLength());
        Assert.Equal(10, activities[1].GetProperty("StartTime").GetDouble());
        Assert.Equal(5, activities[1].GetProperty("Duration").GetDouble());
    }

    [Fact]
    public void MermaidUsesResourceSectionsAndMilliseconds()
    {
        var chart = GanttExporter.ToMermaidGantt(OneCycle());
        Assert.StartsWith("gantt\n", chart);
        Assert.Contains("section M1", chart);
        Assert.Contains("section M2", chart);
        Assert.Contains("Stage 1 :t1, 1970-01-01 00:00:00.000, 10000ms", chart);
        Assert.Contains("Stage 2 :t2, 1970-01-01 00:00:10.000, 5000ms", chart);
    }

    [Fact]
    public void SvgHasOneScaledBarPerActivityAndEscapesTheTitle()
    {
        const string title = "M1 & M2 <test>";
        XNamespace ns = "http://www.w3.org/2000/svg";
        var svg = XElement.Parse(GanttExporter.ToSvg(OneCycle(), title));
        Assert.Equal(ns + "svg", svg.Name);
        Assert.Equal(title, svg.Element(ns + "title")!.Value);
        var bars = svg.Elements(ns + "g").Elements(ns + "rect").ToArray();
        Assert.Equal(2, bars.Length);
        Assert.Equal(2 * (double)bars[1].Attribute("width")!, (double)bars[0].Attribute("width")!, 1);
        Assert.NotEqual(bars[0].Attribute("y")!.Value, bars[1].Attribute("y")!.Value);
    }

    [Fact]
    public void HtmlEmbedsTheChartAndAnEscapedReportTitle()
    {
        var trace = OneCycle();
        var report = GanttExporter.ToHtml(trace, "<Line A>");
        Assert.StartsWith("<!DOCTYPE html>", report);
        Assert.Contains("<title>&lt;Line A&gt;</title>", report);
        Assert.Contains(GanttExporter.ToSvg(trace), report);
        Assert.Contains("<table>", report);
    }

    [Fact]
    public void ExportAllCreatesExactlyFiveFilesWithTheRequestedStem()
    {
        var temp = Directory.CreateTempSubdirectory("PlanningDES-");
        try
        {
            var trace = OneCycle();
            string folder = Path.Combine(temp.FullName, "charts");
            GanttExporter.ExportAll(trace, folder, "cycle");
            var expected = new Dictionary<string, string>
            {
                ["csv"] = GanttExporter.ToCsv(trace), ["json"] = GanttExporter.ToJson(trace),
                ["mmd"] = GanttExporter.ToMermaidGantt(trace), ["svg"] = GanttExporter.ToSvg(trace),
                ["html"] = GanttExporter.ToHtml(trace)
            };
            Assert.Equal(expected.Count, Directory.GetFiles(folder).Length);
            foreach (var (extension, contents) in expected)
                Assert.Equal(contents, File.ReadAllText(Path.Combine(folder, $"cycle.{extension}")));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void FactoryPipelineDominatesSerialScheduleAndMeasuresResourceUse()
    {
        var p = new SmallFactory();
        var fast = Events(p, Pipeline);
        var slow = Events(p, FactoryCycle + " " + FactoryCycle);
        var entries = CompareSchedules(p, fast, slow, 2, 25, 30);
        var best = entries[0].Metrics;
        Assert.Equal(8, best.EventCount);
        Assert.Equal(2u, best.MaxParallelism);
        Assert.Equal(.75, best.MeanParallelism);
        Assert.Equal(1.2, best.TimeWeightedParallelism, 8);
        Assert.Equal(.8, best.ResourceUtilization["M1"], 8);
        Assert.Equal(.4, best.ResourceUtilization["M2"], 8);
        Assert.Equal(.6, best.AverageResourceUtilization, 8);
        Assert.Equal(5, best.ResourceIdleTime["M1"]);
        Assert.Equal(15, best.ResourceIdleTime["M2"]);
        Assert.Equal(1u, entries[1].Metrics.MaxParallelism);
    }

    [Fact]
    public void ConcurrentAssemblyFeedsDominateSerialFeedsForTheSameOrder()
    {
        var entries = CompareSchedules(Fms, AssemblyBatch(true), AssemblyBatch(false), 1, 490, 540);
        Assert.Equal(44, entries[0].Metrics.EventCount);
        Assert.Equal(8, entries[0].Metrics.ResourceUtilization.Count);
        Assert.Equal(80d / 490, entries[0].Metrics.ResourceUtilization["AM"], 8);
        Assert.Equal(2u, entries[0].Metrics.MaxParallelism);
        Assert.Equal(1u, entries[1].Metrics.MaxParallelism);
    }

    private static IReadOnlyList<ComparisonEntry> CompareSchedules(ISchedulingProblem p, AbstractEvent[] fast,
        AbstractEvent[] slow, int products, float bestTime, float serialTime)
    {
        var entries = SequenceComparator.Compare(p, [("serial", slow, null), ("A|B", fast, 2.5)], products);
        Assert.Equal(new[] { "A|B", "serial" }, entries.Select(e => e.Name));
        Assert.All(entries, e => Assert.True(e.Metrics.IsValid));
        var best = entries[0].Metrics;
        var slower = entries[1].Metrics;
        Assert.Equal(2.5, best.ComputationTimeMs);
        Assert.Equal(bestTime, best.Makespan);
        Assert.Equal(serialTime, slower.Makespan);
        Assert.Equal(0, best.RelativeMakespanGapPercent);
        Assert.True(slower.RelativeMakespanGapPercent > 0);
        Assert.Equal(100d * (serialTime - bestTime) / bestTime, slower.RelativeMakespanGapPercent, 5);
        Assert.Equal(best.TotalEnergy, slower.TotalEnergy, 8);
        Assert.True(best.IsParetoOptimal);
        Assert.False(slower.IsParetoOptimal);

        var markdown = SequenceComparator.FormatMarkdownTable(entries);
        Assert.StartsWith("| Name | Makespan | Gap % | Energy |", markdown);
        Assert.Contains($"| A\\|B | {bestTime} | 0 |", markdown);
        Assert.Contains($"| serial | {serialTime} |", markdown);
        var ascii = SequenceComparator.FormatAsciiTable(entries);
        Assert.StartsWith("+-", ascii);
        Assert.Contains("Pareto", ascii);
        Assert.Contains("| A|B", ascii);
        Assert.Contains("| serial", ascii);
        Assert.Single(ascii.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Length).Distinct());
        return entries;
    }

    [Fact]
    public void InvalidShortPrefixCannotSetTheBaselineOrJoinTheFrontier()
    {
        var p = new SmallFactory();
        var cycle = Events(p, FactoryCycle);
        var entries = SequenceComparator.Compare(p, [("complete", cycle, null), ("prefix", cycle[..2], null)], 1);
        Assert.False(entries[0].Metrics.IsValid);
        Assert.False(entries[0].Metrics.IsParetoOptimal);
        Assert.True(entries[1].Metrics.IsValid);
        Assert.True(entries[1].Metrics.IsParetoOptimal);
        Assert.Equal(0, entries[1].Metrics.RelativeMakespanGapPercent);
    }
}
