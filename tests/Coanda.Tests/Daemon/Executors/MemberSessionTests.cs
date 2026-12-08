using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Agents;
using Coanda.Daemon.Executors;
using Coanda.Daemon.Executors.ClaudeCode;
using Coanda.Tests.Daemon.Modules;

namespace Coanda.Tests.Daemon.Executors;

/// <summary>
/// Sessions of group members on the Claude Code adapter, each with session files in a folder of its own in one work
/// path: every process of a member's session, a resume after a daemon restart included, writes its persona and skills
/// there and is told that folder; a sibling's writes never reach it; and the settings evidence check holds each
/// member's process to itself.
/// </summary>
public sealed class MemberSessionTests : IDisposable
{
    private const string Project = "alpha";
    private const string ValidReview = """{"verdict":"clean","summary":"reviewed"}""";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly SpawnCaps Caps = new(2.5m, TimeSpan.FromMinutes(30));
    private static readonly SessionFolder First = SessionFolder.OfMember(2, 1, "adversarial-review");
    private static readonly SessionFolder Second = SessionFolder.OfMember(2, 2, "conformance-review");

    /// <summary>The skills as shipped, by path relative to the skills root, as the fake records what it finds.</summary>
    private static readonly Dictionary<string, string> Shipped = new(StringComparer.Ordinal)
    {
        ["check"] = "<folder>",
        ["check/SKILL.md"] = "Check it.",
        ["greet"] = "<folder>",
        ["greet/SKILL.md"] = "Say hello.",
    };

    private readonly TemporaryHome temp = new();
    private readonly Guid flowRunId = Ids.New();
    private readonly StandInModuleDirectory docs = StandInModuleDirectory.Write("docs", "1.0.0");
    private readonly IReadOnlyList<SessionSkill> skills;

    public MemberSessionTests() =>
        skills =
        [
            new SessionSkill("greet", "docs", docs.WriteSkill("greet", "Say hello.")),
            new SessionSkill("check", "docs", docs.WriteSkill("check", "Check it.")),
        ];

    private static AgentDefinition Reviewer => SoftwareAgents.ReviewerAdversarial with { Skills = ["greet", "check"] };

    private static AnswerSchema Reviews => SoftwareAgents.ReviewerAdversarial.ResolveAnswerSchema();

    private string WorkDirectory => temp.Home.FlowRunWorkPath(Project, flowRunId);

    public void Dispose()
    {
        docs.Dispose();
        temp.Dispose();
    }

    [Fact]
    public async Task A_members_spawn_and_its_resume_write_its_persona_and_skills_in_its_folder_and_each_process_is_told_that_folder()
    {
        using var fake = new FakeClaude(FakeClaude.Answering("I could not decide.", 0.1m, 0.1m), FakeClaude.Answering(ValidReview, 0.1m, 0.2m));
        ClaudeCodeExecutor executor = fake.Executor(temp.Home);

        SessionHandle handle = await executor.SpawnAsync(Reviewer, "context", WorkDirectory, Caps, Reviews, null, null, skills, First, None);
        await executor.CollectAsync(handle, None);
        File.Delete(Path.Combine(First.PathIn(WorkDirectory), "persona.md"));
        await executor.ResumeAsync(handle, "again", None);
        await executor.CollectAsync(handle, None);

        string persona = ClaudeCodeInvocation.Persona(Reviewer.Persona, skills, First);
        Assert.Equal(2, fake.Starts.Count);
        foreach (FakeClaude.Start start in fake.Starts)
        {
            Assert.Equal(".coanda/members/2/1-adversarial-review/persona.md", start.After("--append-system-prompt-file"));
            Assert.Equal(persona, start.Persona);
            Assert.Equal(Shipped, start.Skills);
            Assert.Equal(First.SkillsRootIn(WorkDirectory), GuardOf(start).SkillsRoot);
        }

        // the persona every process reads names the folder and each skill in it; the first process's prompt names its files
        Assert.Contains("Your session's files are in .coanda/members/2/1-adversarial-review/ under your working directory", persona, StringComparison.Ordinal);
        Assert.Contains("- greet: .coanda/members/2/1-adversarial-review/skills/greet/SKILL.md\n", persona, StringComparison.Ordinal);
        Assert.Contains(
            "The parcel's record is in .coanda/members/2/1-adversarial-review/parcel.md and this context is in .coanda/members/2/1-adversarial-review/prompt.md",
            fake.Starts[0].Input,
            StringComparison.Ordinal);

        // nothing of the member's was written where a lone agent step's files go
        Assert.False(File.Exists(Path.Combine(WorkDirectory, ".coanda", "persona.md")));
        Assert.False(Directory.Exists(SessionFiles.SkillsRootIn(WorkDirectory)));
    }

    [Fact]
    public async Task A_members_session_a_new_executor_found_from_its_record_resumes_in_its_own_folder_and_is_told_it()
    {
        using var fake = new FakeClaude(
            FakeClaude.Answering("I could not decide.", cost: 0.5m, totalCost: 0.5m, waitFor: "release"),
            FakeClaude.Answering(ValidReview, cost: 0.25m, totalCost: 0.75m));
        SessionHandle handle = await fake.Executor(temp.Home).SpawnAsync(Reviewer, "context", WorkDirectory, Caps, Reviews, null, null, skills, First, None);
        await Until(() => fake.Starts.Count == 1);
        File.Delete(Path.Combine(First.PathIn(WorkDirectory), "persona.md"));
        Directory.Delete(First.SkillsRootIn(WorkDirectory), recursive: true);

        ClaudeCodeExecutor restarted = fake.Executor(temp.Home);
        ReattachedSession reattached = Assert.IsType<ReattachedSession>(await restarted.ReattachAsync(handle, access: null, None));
        fake.Release();
        AgentStepOutcome outcome = await AgentStep.ReattachAsync(restarted, reattached, Reviewer, launchedSkills: null, spend: null, CancellationToken.None, None, None);

        Assert.IsType<AgentStepOutcome.Answered>(outcome);
        FakeClaude.Start resume = fake.Starts[1];
        Assert.Equal(handle.Id.ToString(), resume.After("--resume"));
        Assert.Equal(First.PersonaFile, resume.After("--append-system-prompt-file"));
        Assert.Equal(ClaudeCodeInvocation.Persona(Reviewer.Persona, skills, First), resume.Persona);
        Assert.Equal(Shipped, resume.Skills);
        Assert.Equal(First.SkillsRootIn(WorkDirectory), GuardOf(resume).SkillsRoot);
        Assert.False(File.Exists(Path.Combine(WorkDirectory, ".coanda", "persona.md")));
    }

    [Fact]
    public async Task A_members_session_spawned_on_an_overlays_model_resumes_on_it_after_a_restart_though_the_agent_handed_back_names_the_published_one()
    {
        using var fake = new FakeClaude(
            FakeClaude.Answering("I could not decide.", cost: 0.5m, totalCost: 0.5m, waitFor: "release"),
            FakeClaude.Answering(ValidReview, cost: 0.25m, totalCost: 0.75m));
        var overlaid = new ModelSpec(Reviewer.Model.Vendor, "claude-opus-5-5", "low");
        Assert.NotEqual(Reviewer.Model, overlaid);
        SessionHandle handle = await fake.Executor(temp.Home).SpawnAsync(
            Reviewer with { Model = overlaid }, "context", WorkDirectory, Caps, Reviews, null, null, skills, First, None);
        await Until(() => fake.Starts.Count == 1);

        // The advancer hands a reattach the agent rebuilt from the hash its launch recorded, which names the published model.
        ClaudeCodeExecutor restarted = fake.Executor(temp.Home);
        ReattachedSession reattached = Assert.IsType<ReattachedSession>(await restarted.ReattachAsync(handle, access: null, None));
        fake.Release();
        AgentStepOutcome outcome = await AgentStep.ReattachAsync(restarted, reattached, Reviewer, launchedSkills: null, spend: null, CancellationToken.None, None, None);

        Assert.IsType<AgentStepOutcome.Answered>(outcome);
        Assert.Equal(2, fake.Starts.Count);
        Assert.Equal(handle.Id.ToString(), fake.Starts[1].After("--resume"));
        Assert.All(fake.Starts, start => Assert.Equal((overlaid.Model, overlaid.Effort), (start.After("--model"), start.After("--effort"))));
        Assert.Equal(First.PersonaFile, fake.Starts[1].After("--append-system-prompt-file"));
    }

    [Fact]
    public async Task A_members_resume_replacing_its_skills_and_persona_leaves_a_siblings_files_in_the_same_work_path_as_they_were()
    {
        using var fake = new FakeClaude(FakeClaude.Answering("I could not decide.", 0.1m, 0.1m), FakeClaude.Answering(ValidReview, 0.1m, 0.1m), FakeClaude.Answering(ValidReview, 0.1m, 0.2m));
        ClaudeCodeExecutor executor = fake.Executor(temp.Home);
        SessionHandle first = await executor.SpawnAsync(Reviewer, "context", WorkDirectory, Caps, Reviews, null, null, skills, First, None);
        await executor.CollectAsync(first, None);
        SessionHandle second = await executor.SpawnAsync(Reviewer, "context", WorkDirectory, Caps, Reviews, null, null, [skills[0]], Second, None);
        await executor.CollectAsync(second, None);
        string[] sibling = Snapshot(Second.PathIn(WorkDirectory));

        await executor.ResumeAsync(first, "again", None);
        await executor.CollectAsync(first, None);

        Assert.Equal(3, fake.Starts.Count);
        Assert.Equal(sibling, Snapshot(Second.PathIn(WorkDirectory)));
        Assert.Equal(["persona.md=" + ClaudeCodeInvocation.Persona(Reviewer.Persona, [skills[0]], Second), "skills/greet/SKILL.md=Say hello."], sibling);
    }

    [Fact]
    public async Task The_settings_evidence_check_refuses_one_members_process_and_collects_its_siblings_answer()
    {
        using var fake = new FakeClaude(new { settings = "skipped", version = "2.1.999", result = "hang" }, FakeClaude.Answering(ValidReview, 0.1m, 0.1m));
        ClaudeCodeExecutor executor = fake.Executor(temp.Home);
        SessionHandle refused = await executor.SpawnAsync(SoftwareAgents.ReviewerAdversarial, "context", WorkDirectory, Caps, Reviews, null, null, [], First, None);
        await Until(() => fake.Starts.Count == 1);
        SessionHandle answering = await executor.SpawnAsync(SoftwareAgents.ReviewerConformance, "context", WorkDirectory, Caps, Reviews, null, null, [], Second, None);

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => executor.CollectAsync(refused, None).AsTask().WaitAsync(TimeSpan.FromSeconds(30)));
        CollectedAnswer answer = await executor.CollectAsync(answering, None);

        Assert.StartsWith("The session's settings document, and with it its tool guard, was not applied by claude CLI 2.1.999", failure.Message, StringComparison.Ordinal);
        await Until(() => FakeClaude.Finished(fake.Starts[0].Pid));
        Assert.Equal(ValidReview, answer.Answer);
        Assert.True(FakeClaude.Finished(fake.Starts[1].Pid));
        Assert.Equal(new[] { answering.Id, refused.Id }.Order(), (await executor.ListAsync(None)).Select(h => h.Id).Order());
    }

    private static ToolGuardRules GuardOf(FakeClaude.Start start)
    {
        JsonElement hook = JsonDocument.Parse(start.After("--settings") ?? string.Empty).RootElement
            .GetProperty("hooks").GetProperty("PreToolUse")[0].GetProperty("hooks")[0];
        List<string> arguments = [.. hook.GetProperty("args").EnumerateArray().Select(a => a.GetString() ?? string.Empty)];
        return ToolGuardRules.Parse(arguments, out _) ?? throw new InvalidOperationException("The hook's arguments do not parse.");
    }

    /// <summary>Every file under <paramref name="path"/>, by its path under it with forward slashes, with its content.</summary>
    private static string[] Snapshot(string path) =>
        [.. Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Select(file => $"{Path.GetRelativePath(path, file).Replace('\\', '/')}={File.ReadAllText(file)}")
            .Order(StringComparer.Ordinal)];

    private static async Task Until(Func<bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException("The condition did not hold within 30 seconds.");
            }

            await Task.Delay(50);
        }
    }
}
