using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PlanningDES.Problems.Fjsp;

/// <summary>An eligible machine (numbered from one) and its processing time.</summary>
public sealed record FjspMachineOption(int MachineId, float ProcessingTime);

/// <summary>One zero-based step of a job. Exactly one option is used per execution.</summary>
public sealed record FjspOperation(int JobId, int OperationIndex, IReadOnlyList<FjspMachineOption> Options);

/// <summary>A job with operations in processing order.</summary>
public sealed record FjspJob(int JobId, IReadOnlyList<FjspOperation> Operations);

/// <summary>A flexible job shop with machines numbered from 1 through <see cref="MachineCount"/>.</summary>
public sealed record FjspInstance(string Name, int MachineCount, IReadOnlyList<FjspJob> Jobs)
{
    /// <summary>Reads a Brandimarte/Fattahi instance, using the file name without its extension as the name.</summary>
    public static FjspInstance ParseFile(string filePath) =>
        Parse(File.ReadAllText(filePath), Path.GetFileNameWithoutExtension(filePath));

    /// <summary>Reads a classic OR-Library / Taillard Job Shop file.</summary>
    public static FjspInstance ParseJobShopFile(string filePath, bool? zeroBasedMachines = null) =>
        ParseJobShop(File.ReadAllText(filePath), Path.GetFileNameWithoutExtension(filePath), zeroBasedMachines);

    /// <summary>Parses a header followed by one line per job. Job and operation indices start at zero.</summary>
    /// <remarks>Blank lines and text following # or // are ignored. Machine numbers are preserved.</remarks>
    /// <exception cref="FormatException">A record is incomplete, inconsistent or has invalid values.</exception>
    public static FjspInstance Parse(string content, string name = "FJSP")
    {
        ArgumentNullException.ThrowIfNull(content);
        using var reader = new StringReader(content);
        int line = 0;
        FormatException Error(string message) => new($"{name}, line {line}: {message}");

        string[] ReadFields()
        {
            while (reader.ReadLine() is { } text)
            {
                line++;
                int hash = text.IndexOf('#');
                if (hash >= 0) text = text[..hash];
                int slashes = text.IndexOf("//", StringComparison.Ordinal);
                if (slashes >= 0) text = text[..slashes];
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            }
            return [];
        }

        var fields = ReadFields();
        int position = 0;
        int ReadCount(string field)
        {
            if (position >= fields.Length || !int.TryParse(fields[position++], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int value) || value <= 0)
                throw Error($"Expected a positive integer for {field}.");
            return value;
        }

        float ReadPositiveNumber(string field)
        {
            if (position >= fields.Length || !float.TryParse(fields[position++], NumberStyles.Float,
                    CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value) || value <= 0)
                throw Error($"Expected a positive finite number for {field}.");
            return value;
        }

        if (fields.Length is not (2 or 3)) throw Error("Expected jobs, machines and an optional average.");
        int jobCount = ReadCount("job count");
        int machines = ReadCount("machine count");
        if (fields.Length == 3) ReadPositiveNumber("average machines per operation");

        var jobs = new List<FjspJob>();
        for (int j = 0; j < jobCount; j++)
        {
            fields = ReadFields();
            position = 0;
            int operationCount = ReadCount($"operation count of job {j}");
            var operations = new List<FjspOperation>();
            for (int o = 0; o < operationCount; o++)
            {
                int optionCount = ReadCount("option count");
                var options = new List<FjspMachineOption>();
                var seen = new HashSet<int>();
                for (int k = 0; k < optionCount; k++)
                {
                    int machine = ReadCount("machine number");
                    if (machine > machines || !seen.Add(machine))
                        throw Error($"Invalid or repeated machine {machine} for job {j}, operation {o}.");
                    options.Add(new(machine, ReadPositiveNumber("processing time")));
                }
                operations.Add(new(j, o, options.AsReadOnly()));
            }
            if (position != fields.Length) throw Error($"Unexpected fields after job {j}.");
            jobs.Add(new(j, operations.AsReadOnly()));
        }
        if (ReadFields().Length != 0) throw Error($"Expected only {jobCount} jobs.");
        return new(name, machines, jobs.AsReadOnly());
    }

    /// <summary>
    /// Parses a classic OR-Library / Taillard Job Shop instance (<c>jobs machines</c> followed by one line per job
    /// containing <c>machine time</c> pairs). Automatically detects 0-based vs 1-based machine indices when
    /// <paramref name="zeroBasedMachines"/> is null.
    /// </summary>
    public static FjspInstance ParseJobShop(string content, string name = "JSP", bool? zeroBasedMachines = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var reader = new StringReader(content);
        int line = 0;
        FormatException Error(string message) => new($"{name}, line {line}: {message}");

        string[] ReadFields()
        {
            while (reader.ReadLine() is { } text)
            {
                line++;
                int hash = text.IndexOf('#');
                if (hash >= 0) text = text[..hash];
                int slashes = text.IndexOf("//", StringComparison.Ordinal);
                if (slashes >= 0) text = text[..slashes];
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            }
            return [];
        }

        var header = ReadFields();
        if (header.Length != 2
            || !int.TryParse(header[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int jobCount) || jobCount <= 0
            || !int.TryParse(header[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int machineCount) || machineCount <= 0)
        {
            throw Error("Expected '<jobCount> <machineCount>' header.");
        }

        var rawJobs = new List<List<(int Machine, float Time)>>(jobCount);
        int minMachine = int.MaxValue;
        int maxMachine = int.MinValue;

        for (int j = 0; j < jobCount; j++)
        {
            var fields = ReadFields();
            if (fields.Length == 0 || fields.Length % 2 != 0)
                throw Error($"Job {j} must contain pairs of '<machine> <time>'.");

            var ops = new List<(int Machine, float Time)>(fields.Length / 2);
            for (int idx = 0; idx < fields.Length; idx += 2)
            {
                if (!int.TryParse(fields[idx], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
                    throw Error($"Invalid machine index at job {j}, op {idx / 2}.");
                if (!float.TryParse(fields[idx + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float t)
                    || !float.IsFinite(t) || t <= 0f)
                    throw Error($"Invalid processing time at job {j}, op {idx / 2}.");
                if (m < minMachine) minMachine = m;
                if (m > maxMachine) maxMachine = m;
                ops.Add((m, t));
            }
            rawJobs.Add(ops);
        }

        if (ReadFields().Length != 0) throw Error($"Expected only {jobCount} jobs.");

        bool shiftZeroBased = zeroBasedMachines ?? (minMachine == 0 && maxMachine < machineCount);
        var jobs = new List<FjspJob>(jobCount);
        for (int j = 0; j < jobCount; j++)
        {
            var operations = new List<FjspOperation>(rawJobs[j].Count);
            for (int o = 0; o < rawJobs[j].Count; o++)
            {
                var (rawM, time) = rawJobs[j][o];
                int machineId = shiftZeroBased ? rawM + 1 : rawM;
                if (machineId < 1 || machineId > machineCount)
                    throw Error($"Machine {rawM} out of range for {machineCount} machines at job {j}, op {o}.");
                operations.Add(new FjspOperation(j, o, new[] { new FjspMachineOption(machineId, time) }));
            }
            jobs.Add(new FjspJob(j, operations.AsReadOnly()));
        }

        return new FjspInstance(name, machineCount, jobs.AsReadOnly());
    }

    /// <summary>Returns a subset containing the first <paramref name="jobCount"/> jobs (useful for fast monolithic tests).</summary>
    public FjspInstance TakeJobs(int jobCount, string? subsetName = null)
    {
        if (jobCount < 1 || jobCount > Jobs.Count)
            throw new ArgumentOutOfRangeException(nameof(jobCount), $"Must be between 1 and {Jobs.Count}.");

        var subset = Jobs.Take(jobCount)
            .Select((job, j) => new FjspJob(j, job.Operations
                .Select((op, o) => new FjspOperation(j, o, op.Options)).ToList().AsReadOnly()))
            .ToList()
            .AsReadOnly();

        return new FjspInstance(subsetName ?? $"{Name}_J{jobCount}", MachineCount, subset);
    }
}
