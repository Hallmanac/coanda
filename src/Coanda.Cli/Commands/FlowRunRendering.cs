using System.Globalization;
using System.Text.Json;
using Coanda.Core;
using Coanda.Daemon.Api.Endpoints;

namespace Coanda.Cli.Commands;

/// <summary>
/// What <c>coa flow-run list</c> and <c>coa flow-run show</c> print, as plain text built from the
/// daemon's views alone, so a test over the endpoints can read exactly what a person would. The lines
/// <see cref="Show"/> returns are printable as they are; the list's cells are escaped where they are printed.
/// </summary>
internal static class FlowRunRendering
{
    public static readonly string[] ListColumns = ["Id", "Flow", "Status", "Step", "Started"];

    public static string[] ListRow(FlowRunView flowRun) =>
    [
        Ids.Short(flowRun.Id),
        $"{flowRun.FlowName} v{flowRun.FlowVersion}",
        flowRun.Status,
        flowRun.CurrentStep,
        flowRun.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
    ];

    public static IReadOnlyList<string> Show(FlowRunView flowRun)
    {
        List<string> lines =
        [
            Pair("Flow run", flowRun.Id.ToString()),
            Pair("Flow", $"{flowRun.FlowName} v{flowRun.FlowVersion} ({flowRun.FlowHash})"),
            Pair("Parcel", flowRun.ParcelId.ToString()),
            Pair("Status", flowRun.Status),
        ];

        if (flowRun.ParentFlowRunId is Guid parent)
        {
            lines.Add(Pair("Parent", parent.ToString()));
            lines.Add(Pair("Depth", flowRun.Depth.ToString(CultureInfo.InvariantCulture)));
        }

        switch (flowRun.Status)
        {
            case "paused":
                lines.Add(Pair("Reason", flowRun.PauseReason ?? string.Empty));
                lines.Add(Pair("Lever", flowRun.Lever ?? string.Empty));
                break;
            case "ended":
                lines.Add(Pair("Outcome", flowRun.Outcome ?? string.Empty));
                break;
            case "stopped":
                lines.Add(Pair("Reason", flowRun.StopReason ?? string.Empty));
                break;
        }

        lines.Add("Steps");
        foreach (FlowRunStepView step in flowRun.Steps)
        {
            lines.Add(Step(step));
            lines.AddRange(Entries(step));
            lines.AddRange(Hashes(step));
            lines.AddRange(Model(step));
        }

        // An answer or a result is an agent's or a module's text, member names included, so every line is
        // printed with its control characters escaped and a line break in a value cannot start a new line.
        return [.. lines.Select(Printable.Text)];
    }

    /// <summary>
    /// The step, the agent or system step it names, and, once recorded, what came back. A group's member is listed
    /// indented under its group, which it follows, with what that member spent and why it has no answer when it has none.
    /// </summary>
    public static string Step(FlowRunStepView step)
    {
        List<string> parts = [step.Step, string.IsNullOrEmpty(step.Performer) ? step.Kind : $"{step.Kind} {step.Performer}"];
        JsonElement? recorded = step.Answer ?? step.Result;
        if (recorded is JsonElement document)
        {
            parts.AddRange(Fields(document));
        }

        if (step.Measurement is { } measurement)
        {
            parts.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"tokens {measurement.Tokens}, cost ${measurement.CostUsd:0.00##}, {measurement.Duration.TotalSeconds:0.#}s"));
        }

        if (step.Group is null)
        {
            return "  " + string.Join("  ", parts);
        }

        parts.Add(string.Create(CultureInfo.InvariantCulture, $"member cost ${step.Cost ?? 0m:0.00##}"));
        if (step.Unanswered is { } unanswered)
        {
            parts.Add($"no answer: {unanswered}");
        }

        return "    " + string.Join("  ", parts);
    }

    /// <summary>
    /// One line under the step for each entry of each top-level list in what it recorded, numbered from one,
    /// so a list the step line leaves out, such as the tasks a discovery answer would derive, can be read
    /// before a person answers the gate that acts on it. An object entry prints its top-level fields as name=value
    /// on its own line, and every value it holds below that, such as the field values of a parcel the entry would
    /// derive, on a line of its own under it as path=value, so the text a gate asks a person to approve is printed whole.
    /// </summary>
    public static IEnumerable<string> Entries(FlowRunStepView step) =>
        (step.Answer ?? step.Result) is { ValueKind: JsonValueKind.Object } document
            ? document.EnumerateObject()
                .Where(field => field.Value.ValueKind == JsonValueKind.Array)
                .SelectMany(field => field.Value.EnumerateArray().SelectMany((entry, index) => EntryLines($"{field.Name}[{index + 1}]", entry)))
            : [];

    /// <summary>
    /// The hashes of the prompt and transcript the session that answered the step kept, one line each and in
    /// full, after the step's entries so a reader of those entries still finds them directly under the step line.
    /// A step with no recorded hashes prints neither.
    /// </summary>
    public static IEnumerable<string> Hashes(FlowRunStepView step)
    {
        if (step.PromptHash is string prompt)
        {
            yield return $"    prompt {prompt}";
        }

        if (step.TranscriptHash is string transcript)
        {
            yield return $"    transcript {transcript}";
        }
    }

    /// <summary>
    /// The model spec an agent step's launch recorded, on a line of its own. When the view carries the model spec of the
    /// agent definition the launch's recorded hash resolves to on this node, a launch that ran on another one, through a
    /// node-local overlay, is marked as differing from it, and a launch whose hash resolves to no definition held here
    /// says so and is not marked. A step that recorded no launch prints nothing.
    /// </summary>
    public static IEnumerable<string> Model(FlowRunStepView step)
    {
        if (step.Model is not { } model)
        {
            yield break;
        }

        yield return step.Published switch
        {
            { Model: null } => $"    model {model}  (its agent's published model spec is not held on this node)",
            { Model: { } published } when published != model => $"    model {model}  differs from its agent's published model spec {published}",
            _ => $"    model {model}",
        };
    }

    /// <summary>The top-level string, number, and boolean fields of a document, as name=value.</summary>
    public static IEnumerable<string> Fields(JsonElement document) =>
        document.ValueKind != JsonValueKind.Object
            ? []
            : document.EnumerateObject()
                .Where(field => field.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                .Select(field => $"{field.Name}={(field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString() : field.Value.GetRawText())}");

    private static IEnumerable<string> EntryLines(string name, JsonElement entry) =>
    [
        "    " + string.Join("  ", [name, .. Entry(entry)]),
        .. entry.ValueKind == JsonValueKind.Object
            ? entry.EnumerateObject()
                .Where(member => member.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                .SelectMany(member => Leaves(member.Name, member.Value))
                .Select(leaf => "      " + leaf)
            : [],
    ];

    /// <summary>Every string, number, boolean, and null a value holds, however deep, as path=value.</summary>
    private static IEnumerable<string> Leaves(string path, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().SelectMany(member => Leaves($"{path}.{member.Name}", member.Value)),
        JsonValueKind.Array => value.EnumerateArray().SelectMany((item, index) => Leaves($"{path}[{index + 1}]", item)),
        JsonValueKind.String => [$"{path}={value.GetString()}"],
        _ => [$"{path}={value.GetRawText()}"],
    };

    private static IEnumerable<string> Entry(JsonElement entry) => entry.ValueKind switch
    {
        JsonValueKind.Object => Fields(entry),
        JsonValueKind.String => [entry.GetString() ?? string.Empty],
        _ => [entry.GetRawText()],
    };

    private static string Pair(string key, string value) => $"{key,-8}{value}";
}
