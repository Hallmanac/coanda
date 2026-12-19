using System.Globalization;
using System.Text.Json;
using Coanda.Core.FlowRuns;
using Coanda.Core.FlowRuns.Events;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Parcels.Events;
using Coanda.Daemon.Executors;

namespace Coanda.Tests.Daemon.Executors;

/// <summary>The cap on the whole context an agent step is given, and the line closing a context it cut.</summary>
public sealed class ContextCapTests
{
    private static readonly Guid ParcelId = Guid.Parse("019a4b2c-0000-7000-8000-00000000abcd");
    private static readonly DateTimeOffset At = new(2026, 11, 4, 9, 30, 0, TimeSpan.Zero);

    private static Guid Id(int n) => Guid.Parse($"019a4b2c-0000-7000-8000-{n:x12}");

    private static Parcel ParcelOf(Guid id, string type, string title, int minutes = 0) =>
        Parcel.Create(new ParcelCreated(id, "coanda", type, "0123456789abcdef", "build", title, "brian", At.AddMinutes(minutes)));

    private static Parcel Own(string title = "The parcel the step runs on") => ParcelOf(ParcelId, "task", title);

    private static readonly FlowStep Plain = new() { Name = "read", Agent = "reader" };

    private static SourceReads Reads(IReadOnlyList<Parcel> parcels, params string[] resolved) =>
        new([], parcels, new HashSet<string>(resolved, StringComparer.OrdinalIgnoreCase), null, null);

    private static int Joined(IEnumerable<string> lines) => string.Join('\n', lines).Length;

    /// <summary>
    /// Asserts <paramref name="context"/> is the longest prefix of whole lines of <paramref name="uncut"/>
    /// that fits the cap with its closing line, and that the closing line counts what was left out.
    /// </summary>
    private static void AssertCut(string context, string[] uncut)
    {
        Assert.True(context.Length <= ContextAssembler.Cap, $"The context is {context.Length} characters long.");
        string[] lines = context.Split('\n');
        string[] kept = lines[..^1];
        Assert.Equal(Fences.Framing, kept[0]);
        Assert.Equal(uncut[..kept.Length], kept);

        int linesLeftOut = uncut.Length - kept.Length;
        int charactersLeftOut = Joined(uncut) - Joined(kept);
        Assert.Equal(ContextAssembler.CutLine(linesLeftOut, charactersLeftOut), lines[^1]);
        Assert.StartsWith(ContextAssembler.CutLabel + ": ", lines[^1], StringComparison.Ordinal);
        Assert.Contains($"cap of {ContextAssembler.Cap.ToString("N0", CultureInfo.InvariantCulture)} characters", lines[^1], StringComparison.Ordinal);
        Assert.Contains($"{linesLeftOut.ToString("N0", CultureInfo.InvariantCulture)} line", lines[^1], StringComparison.Ordinal);
        Assert.Contains($"{charactersLeftOut.ToString("N0", CultureInfo.InvariantCulture)} character", lines[^1], StringComparison.Ordinal);
        Assert.Contains(".coanda/", lines[^1], StringComparison.Ordinal);

        // keeping the next line, with the closing line that would then be written, passes the cap
        string[] more = uncut[..(kept.Length + 1)];
        Assert.True(Joined([.. more, ContextAssembler.CutLine(uncut.Length - more.Length, Joined(uncut) - Joined(more))]) > ContextAssembler.Cap);
    }

    [Fact]
    public void A_type_source_whose_open_parcels_together_pass_the_cap_is_cut_at_a_whole_line_and_closed_with_the_cut_line()
    {
        Parcel[] open =
        [
            .. Enumerable.Range(1, 5).Select(n =>
            {
                Parcel parcel = ParcelOf(Id(n), "decision", $"Decision {n}", n);
                parcel.Apply(new ParcelFieldSet(parcel.Id, "claim", FieldValue.OfText(new string('d', ParcelCaps.TextLength - 1)), "brian", At));
                return parcel;
            }),
        ];
        FlowStep step = Plain with { Sources = [new FlowSource { Type = "decision" }] };
        SourceReads reads = Reads(open, "decision");
        string[] uncut = ContextAssembler.Uncut(Own(), step, [], reads);
        Assert.True(Joined(uncut) > ContextAssembler.Cap);

        AssembledContext assembled = ContextAssembler.AssembleCapped(Own(), step, [], reads);

        AssertCut(assembled.Text, uncut);
        Assert.True(assembled.IsCut);
        Assert.Equal(assembled.Text, ContextAssembler.Assemble(Own(), step, [], reads));
        Assert.Equal(uncut.Length - (assembled.Text.Split('\n').Length - 1), assembled.LinesLeftOut);
    }

    [Fact]
    public void An_earlier_steps_answer_longer_than_the_cap_by_itself_is_left_out_and_the_lines_before_it_are_kept()
    {
        FlowRun run = FlowRun.Create(new FlowRunStarted(Id(1), ParcelId, "build", 1, "hash", "brian", "write", StepKind.AgentStep, "agent", At));
        string summary = new('s', ContextAssembler.Cap + 1);
        run.Apply(new AgentStepAnswered(
            Id(1), "write", "agent", "agenthash", new Coanda.Core.Agents.ModelSpec("v", "m", "e"),
            JsonDocument.Parse($$"""{"verdict":"done","summary":"{{summary}}"}""").RootElement.Clone(),
            new Measurement(1, 0m, 1, TimeSpan.Zero), At));
        run.Apply(new StepStarted(Id(1), "read", StepKind.AgentStep, "agent", At));
        FlowStep step = Plain with { Sources = [new FlowSource { Step = "write" }] };
        string[] uncut = ContextAssembler.Uncut(Own(), step, run.Steps, SourceReads.None);

        AssembledContext assembled = ContextAssembler.AssembleCapped(Own(), step, run.Steps, SourceReads.None);

        AssertCut(assembled.Text, uncut);
        Assert.Equal(1, assembled.LinesLeftOut);
        Assert.Equal(uncut[^1].Length + 1, assembled.CharactersLeftOut);
        Assert.DoesNotContain(summary, assembled.Text, StringComparison.Ordinal);
    }

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    /// <summary>Records <paramref name="answer"/> as the answer of the reviews group's member <paramref name="step"/>, run by <paramref name="agent"/>.</summary>
    private static void Reviewed(FlowRun run, string step, string agent, object answer) =>
        run.Apply(new AgentStepAnswered(
            run.Id, step, agent, "agenthash", new Coanda.Core.Agents.ModelSpec("v", "m", "e"), Json(answer), new Measurement(1, 0m, 1, TimeSpan.Zero), At, Group: "reviews"));

    [Fact]
    public void The_shipped_fix_steps_context_keeps_the_security_reviews_line_whole_when_a_later_source_line_passes_the_cap()
    {
        FlowStep fix = SoftwareFlows.Build.Step("fix") ?? throw new InvalidOperationException("The shipped build flow has no fix step.");
        string Bounded(int length) => new('b', length);

        // a first pass whose reviews objected, with a security review at every bound of the reviewers' answer
        FlowRun run = FlowRun.Create(new FlowRunStarted(Id(1), ParcelId, "build", 1, "hash", "brian", "gates", StepKind.SystemStep, "software/gates", At));
        run.Apply(new SystemStepCompleted(run.Id, "gates", "software/gates", Json(new { verdict = "done" }), At));
        run.Apply(new GroupStepStarted(run.Id, "reviews", ["adversarial-review", "conformance-review", "security-review"], At));
        run.Apply(new GroupMembersEntered(
            run.Id,
            "reviews",
            [new("adversarial-review", "reviewer-adversarial"), new("conformance-review", "reviewer-conformance"), new("security-review", "reviewer-security")],
            At));
        Reviewed(run, "adversarial-review", "reviewer-adversarial", new { verdict = "clean" });
        Reviewed(run, "conformance-review", "reviewer-conformance", new { verdict = "clean" });
        Reviewed(run, "security-review", "reviewer-security", new
        {
            verdict = "not-clean",
            summary = Bounded(2000),
            findings = Enumerable.Range(0, 20).Select(_ => new { title = Bounded(200), detail = Bounded(1500), location = Bounded(300) }),
        });
        run.Apply(new GroupJoined(run.Id, "reviews", Json(new { verdict = "not-clean" }), At));
        run.Apply(new StepStarted(run.Id, "fix", StepKind.AgentStep, "fix", At));
        run.Apply(new AgentStepAnswered(run.Id, "fix", "fix", "agenthash", new Coanda.Core.Agents.ModelSpec("v", "m", "e"), Json(new { verdict = "done" }), new Measurement(1, 0m, 1, TimeSpan.Zero), At));

        // then gates that failed with a reason longer than the cap by itself, which routes to fix again
        run.Apply(new StepStarted(run.Id, "gates", StepKind.SystemStep, "software/gates", At));
        run.Apply(new SystemStepCompleted(run.Id, "gates", "software/gates", Json(new { verdict = "failed", reason = new string('r', ContextAssembler.Cap) }), At));
        run.Apply(new StepStarted(run.Id, "fix", StepKind.AgentStep, "fix", At));

        string[] uncut = ContextAssembler.Uncut(Own(), fix, run.Steps, SourceReads.None);
        string security = Assert.Single(uncut, line => line.StartsWith("Source `security-review`:", StringComparison.Ordinal));
        int gates = Array.FindIndex(uncut, line => line.StartsWith("Source `gates`:", StringComparison.Ordinal));

        AssembledContext assembled = ContextAssembler.AssembleCapped(Own(), fix, run.Steps, SourceReads.None);

        // the context holds the security review's line whole and closes with the cut line, which falls at the gates line
        AssertCut(assembled.Text, uncut);
        string[] lines = assembled.Text.Split('\n');
        Assert.Contains(security, lines);
        Assert.Equal(security, lines[^2]);
        Assert.Equal(gates, lines.Length - 1);
        Assert.Contains(Bounded(2000), security, StringComparison.Ordinal);
        Assert.Equal(uncut.Length - gates, assembled.LinesLeftOut);
    }

    /// <summary>The own parcel with a title padded so the context assembled without the cap is <paramref name="length"/> characters long.</summary>
    private static Parcel OwnOfLength(int length)
    {
        int without = Joined(ContextAssembler.Uncut(Own("x"), Plain, [], SourceReads.None));
        return Own(new string('x', length - without + 1));
    }

    [Fact]
    public void A_context_of_exactly_the_cap_is_not_cut()
    {
        Parcel parcel = OwnOfLength(ContextAssembler.Cap);
        string[] uncut = ContextAssembler.Uncut(parcel, Plain, [], SourceReads.None);

        AssembledContext assembled = ContextAssembler.AssembleCapped(parcel, Plain, [], SourceReads.None);

        Assert.Equal(ContextAssembler.Cap, assembled.Text.Length);
        Assert.Equal(string.Join('\n', uncut), assembled.Text);
        Assert.False(assembled.IsCut);
        Assert.Equal(0, assembled.CharactersLeftOut);
        Assert.DoesNotContain(assembled.Text.Split('\n'), line => line.StartsWith(ContextAssembler.CutLabel, StringComparison.Ordinal));
    }

    [Fact]
    public void A_context_one_character_over_the_cap_is_cut()
    {
        Parcel parcel = OwnOfLength(ContextAssembler.Cap + 1);
        string[] uncut = ContextAssembler.Uncut(parcel, Plain, [], SourceReads.None);
        Assert.Equal(ContextAssembler.Cap + 1, Joined(uncut));

        AssembledContext assembled = ContextAssembler.AssembleCapped(parcel, Plain, [], SourceReads.None);

        AssertCut(assembled.Text, uncut);
        // the title line passes the cap by itself, so it and the step line after it are left out
        Assert.Equal(2, assembled.LinesLeftOut);
        Assert.Equal([Fences.Framing, "", $"Parcel: {ParcelId}", "Project: `coanda`", "Type: `task`", "Stage: `build`"], assembled.Text.Split('\n')[..^1]);
    }

    [Fact]
    public void Of_many_short_lines_past_the_cap_the_longest_prefix_that_fits_with_its_closing_line_is_kept()
    {
        string[] lines = [Fences.Framing, "", .. Enumerable.Range(0, 40_000).Select(n => $"- {n}")];

        AssembledContext assembled = ContextAssembler.Capped(lines);

        AssertCut(assembled.Text, lines);
    }

    [Fact]
    public void Under_the_cap_the_lines_are_joined_as_they_are()
    {
        string[] lines = [Fences.Framing, "", "Parcel: x"];

        AssembledContext assembled = ContextAssembler.Capped(lines);

        Assert.Equal(new AssembledContext(string.Join('\n', lines), 0, 0), assembled);
    }
}
