using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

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

    /// <summary>Parses a header followed by one line per job. Job and operation indices start at zero.</summary>
    /// <remarks>Blank lines and text following a # are ignored. Machine numbers are preserved.</remarks>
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
                int comment = text.IndexOf('#');
                if (comment >= 0) text = text[..comment];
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
}
