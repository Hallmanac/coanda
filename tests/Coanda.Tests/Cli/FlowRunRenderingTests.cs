using System.Text.Json;
using Coanda.Cli.Commands;
using Coanda.Daemon.Api.Endpoints;

namespace Coanda.Tests.Cli;

/// <summary>
/// <c>coa flow-run show</c> prints an agent's answer, values and member names alike, with every control
/// character escaped, so an answer cannot clear the screen, retitle the terminal, or start a line of its own, and
/// with every character that draws nothing or reorders a line marked, so a person reads every character it holds.
/// </summary>
public sealed class FlowRunRenderingTests
{
    private const string Escape = "\u001B";

    /// <summary>A clear-screen sequence, a set-title sequence, a carriage return, U+009B, and a line feed.</summary>
    private const string Hostile = "before " + Escape + "[2J cleared " + Escape + "]0;owned\u0007 titled\rback \u009B31m csi\nafter";

    [Fact]
    public void An_answer_holding_terminal_sequences_prints_them_as_escaped_text_on_the_lines_it_would_have_without_them()
    {
        IReadOnlyList<string> hostile = FlowRunRendering.Show(FlowRun(Hostile, Escape + "[31mverdict", Escape + "]0;x\u0007title"));
        IReadOnlyList<string> clean = FlowRunRendering.Show(FlowRun("before cleared titled back csi after", "verdict", "title"));

        Assert.All(hostile, line => Assert.DoesNotContain(line, PrintableTests.IsControl));
        string printed = string.Join('\n', hostile);
        Assert.Contains(@"\u001B[2J", printed, StringComparison.Ordinal);
        Assert.Contains(@"\u001B]0;owned\u0007", printed, StringComparison.Ordinal);
        Assert.Contains(@"\u000D", printed, StringComparison.Ordinal);
        Assert.Contains(@"\u009B31m", printed, StringComparison.Ordinal);
        Assert.Contains(@"\u000Aafter", printed, StringComparison.Ordinal);
        Assert.Equal(clean.Count, hostile.Count);

        // The member names an agent supplied print with their escape characters escaped too.
        string step = Assert.Single(hostile, line => line.StartsWith("  build ", StringComparison.Ordinal));
        Assert.Contains(@"\u001B[31mverdict=done", step, StringComparison.Ordinal);
        string entry = Assert.Single(hostile, line => line.StartsWith("    tasks[1]", StringComparison.Ordinal));
        Assert.Contains(@"\u001B]0;x\u0007title=", entry, StringComparison.Ordinal);
        Assert.Contains(@"\u001B[2J", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void An_answer_with_no_control_character_prints_as_it_did()
    {
        IReadOnlyList<string> lines = FlowRunRendering.Show(FlowRun("Use [bold] as text", "verdict", "title"));

        Assert.Contains("  build  agent-step build  summary=Use [bold] as text  verdict=done", lines);
        Assert.Contains("    tasks[1]  title=Use [bold] as text", lines);
    }

    [Fact]
    public void A_group_lists_its_members_indented_under_it_each_with_its_own_cost_and_why_it_has_none_when_it_has_no_answer()
    {
        DateTimeOffset at = new(2026, 11, 20, 9, 10, 0, TimeSpan.Zero);
        JsonElement clean = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["verdict"] = "clean" });
        FlowRunView flowRun = FlowRun("text", "verdict", "title") with
        {
            Steps =
            [
                new FlowRunStepView("reviews", "group-step", string.Empty, at, null, null, null, null, null, null, null, null, null),
                new FlowRunStepView("adversarial", "agent-step", "reviewer", at, null, null, clean, null, null, at, null, null, null, "reviews", 0.5m),
                new FlowRunStepView(
                    "conformance", "agent-step", "reviewer", at, null, null, null, null, null, null, null, null, null, "reviews", 1.25m, "no valid answer\nhere"),
            ],
        };

        IReadOnlyList<string> lines = FlowRunRendering.Show(flowRun);

        Assert.Equal(
            [
                "  reviews  group-step",
                "    adversarial  agent-step reviewer  verdict=clean  member cost $0.50",
                @"    conformance  agent-step reviewer  member cost $1.25  no answer: no valid answer\u000Ahere",
            ],
            lines.SkipWhile(line => line != "Steps").Skip(1));
    }

    [Fact]
    public void A_list_entry_prints_every_value_below_its_top_level_under_it_with_control_characters_escaped()
    {
        JsonElement answer = JsonDocument.Parse(
            """
            {"verdict":"propose","parcels":[{"type":"lesson","title":"Seal records","fields":{"lesson":{"text":"Seal\u001B[2J them.\nAlways."},"provenance":{"text":"Task 1."}},"blockedBy":[2],"repos":[]}]}
            """).RootElement;
        DateTimeOffset at = new(2026, 11, 20, 9, 10, 0, TimeSpan.Zero);
        FlowRunView flowRun = FlowRun("text", "verdict", "title") with
        {
            Steps = [new FlowRunStepView("distill", "agent-step", "distill", at, null, null, answer, null, null, at, null, null, null)],
        };

        IReadOnlyList<string> lines = FlowRunRendering.Show(flowRun);

        Assert.Equal(
            [
                "  distill  agent-step distill  verdict=propose",
                "    parcels[1]  type=lesson  title=Seal records",
                @"      fields.lesson.text=Seal\u001B[2J them.\u000AAlways.",
                "      fields.provenance.text=Task 1.",
                "      blockedBy[1]=2",
            ],
            lines.SkipWhile(line => line != "Steps").Skip(1));
    }

    [Fact]
    public void A_proposed_lessons_title_lesson_and_provenance_print_a_zero_width_space_a_right_to_left_override_and_a_tag_character_as_marks()
    {
        // U+200B draws nothing, U+202E reverses what follows it, and U+E0041 (the tag character for A) draws nothing
        // and is written in UTF-16 as two surrogates; each is marked whole wherever it stands in a proposed lesson.
        const string hidden = "x\u200By\u202Ez\U000E0041.";
        const string marked = @"x\u200By\u202Ez\U000E0041.";
        JsonElement answer = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["verdict"] = "propose",
            ["parcels"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["type"] = "lesson",
                    ["title"] = "Title " + hidden,
                    ["fields"] = new Dictionary<string, object>
                    {
                        ["lesson"] = new Dictionary<string, string> { ["text"] = "Lesson " + hidden },
                        ["provenance"] = new Dictionary<string, string> { ["text"] = "Provenance " + hidden },
                    },
                },
            },
        });
        DateTimeOffset at = new(2026, 11, 20, 9, 10, 0, TimeSpan.Zero);
        FlowRunView flowRun = FlowRun("text", "verdict", "title") with
        {
            Steps = [new FlowRunStepView("distill", "agent-step", "distill", at, null, null, answer, null, null, at, null, null, null)],
        };

        IReadOnlyList<string> lines = FlowRunRendering.Show(flowRun);

        Assert.Equal(
            [
                "  distill  agent-step distill  verdict=propose",
                "    parcels[1]  type=lesson  title=Title " + marked,
                "      fields.lesson.text=Lesson " + marked,
                "      fields.provenance.text=Provenance " + marked,
            ],
            lines.SkipWhile(line => line != "Steps").Skip(1));
        Assert.All(lines, line => Assert.DoesNotContain(line, character => char.IsSurrogate(character) || character is '\u200B' or '\u202E'));
    }

    /// <summary>
    /// A paused flow run whose one step recorded an answer holding <paramref name="text"/> in a string field and
    /// in a list entry's field, with a top-level member named <paramref name="memberName"/> and the list entry's
    /// member named <paramref name="entryName"/>.
    /// </summary>
    private static FlowRunView FlowRun(string text, string memberName, string entryName)
    {
        JsonElement answer = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["summary"] = text,
            [memberName] = "done",
            ["tasks"] = new[] { new Dictionary<string, object> { [entryName] = text } },
        });
        DateTimeOffset at = new(2026, 11, 20, 9, 10, 0, TimeSpan.Zero);
        var step = new FlowRunStepView("build", "agent-step", "build", at, null, null, answer, null, null, at, null, null, null);
        return new FlowRunView(
            Guid.Parse("0192a3b4-0000-7000-8000-00000000abcd"), "alpha", Guid.Parse("0192a3b4-0000-7000-8000-00000000ef01"),
            "build", 1, "hash", "paused", "build", 0, "brian", at, at, [step],
            "Waiting " + Escape + "[2J on a person", "coa flow-run resume", null, null, null,
            Guid.Parse("0192a3b4-0000-7000-8000-00000000abcd"), 0, 0m, null, false, null);
    }
}
