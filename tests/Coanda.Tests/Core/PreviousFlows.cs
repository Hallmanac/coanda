using System.Text.Json;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;
using Coanda.Core.Registry;
using Coanda.Daemon.Definitions;
using Coanda.Modules.Software;
using Fisher;

namespace Coanda.Tests.Core;

/// <summary>
/// Shipped flows as an earlier build carried them, for tests of what a store seeded by that build holds.
/// Every build before the software module was carved out named its five steps without the module's
/// prefix, so these do too.
/// </summary>
public static class PreviousFlows
{
    /// <summary>
    /// The system step names a store seeded by this build or an earlier one validated its flows against:
    /// the core's, the software module's, and the software steps' names before the prefix.
    /// </summary>
    public static IReadOnlySet<string> SystemSteps { get; } =
        new HashSet<string>([.. CoreSystemSteps.All, .. SoftwareSteps.All, .. SoftwareSteps.Unprefixed], StringComparer.Ordinal);

    /// <summary>The build flow as the last build before the prefix shipped it: <see cref="BuildBeforeReviewDiff"/>, with the software steps unprefixed.</summary>
    public static Flow Build => Unprefixed(BuildBeforeReviewDiff);

    /// <summary>
    /// <paramref name="flow"/> as main shipped it before its steps read the project's decisions and lessons: with
    /// every type source naming the <c>decision</c> or <c>lesson</c> type taken out.
    /// </summary>
    public static Flow BeforeRecord(Flow flow) => flow with
    {
        Steps =
        [
            .. flow.Steps.Select(s => s with
            {
                Sources = [.. s.Sources.Where(source => source.Type is not ("decision" or "lesson"))],
            }),
        ],
    };

    /// <summary>
    /// The build flow as main shipped it before its review group ran a security reviewer: today's, with
    /// <c>security-review</c> taken out of the <c>reviews</c> group's members and out of the steps, the fix step's
    /// source naming it taken out, and the spawn cap of 16 and the budget of 25.
    /// </summary>
    public static Flow BuildBeforeSecurity
    {
        get
        {
            const string security = "security-review";
            Flow build = SoftwareFlows.Build;
            FlowStep reviews = build.Step("reviews") ?? throw new InvalidOperationException("The build flow has no reviews group.");
            if (reviews.Members is not ["adversarial-review", "conformance-review", security])
            {
                throw new InvalidOperationException("The reviews group no longer names adversarial-review, conformance-review, and then security-review.");
            }

            return build with
            {
                SpawnCap = 16,
                Budget = 25m,
                Steps =
                [
                    .. build.Steps.Where(s => s.Name != security).Select(s => s with
                    {
                        Members = s.Members is { } members ? [.. members.Where(m => m != security)] : null,
                        Sources = [.. s.Sources.Where(source => source.Step != security)],
                    }),
                ],
            };
        }
    }

    /// <summary>
    /// The build flow as main shipped it before its two reviews ran as one group step: <see cref="BuildBeforeSecurity"/>, with the
    /// <c>reviews</c> group taken out, review-diff's done transition going straight on to adversarial-review again,
    /// adversarial-review sending clean on to conformance-review (cap 5) and not-clean to fix (cap 3),
    /// conformance-review sending clean to open-pr (cap 5) and not-clean to fix (cap 3), and the spawn cap of 12.
    /// </summary>
    public static Flow BuildBeforeGroup
    {
        get
        {
            Flow build = BuildBeforeSecurity;
            FlowStep reviews = build.Step("reviews") ?? throw new InvalidOperationException("The build flow has no reviews group.");
            IReadOnlyList<string> members = reviews.Members ?? throw new InvalidOperationException("The reviews group names no member.");
            if (members is not ["adversarial-review", "conformance-review"])
            {
                throw new InvalidOperationException("The reviews group no longer names adversarial-review and then conformance-review.");
            }

            return build with
            {
                SpawnCap = 12,
                Steps =
                [
                    .. build.Steps.Where(s => s.Name != reviews.Name).Select(s => s.Name switch
                    {
                        "adversarial-review" => s with { Transitions = [On("clean", "conformance-review", 5), On("not-clean", "fix", 3)] },
                        "conformance-review" => s with { Transitions = [On("clean", "open-pr", 5), On("not-clean", "fix", 3)] },
                        _ => s with
                        {
                            Transitions = [.. s.Transitions.Select(t => t.Target == reviews.Name ? t with { Target = "adversarial-review" } : t)],
                        },
                    }),
                ],
            };
        }
    }

    /// <summary>The build flow as main shipped it before its build, conformance-review, and fix steps read the project's decisions and lessons.</summary>
    public static Flow BuildBeforeRecord => BeforeRecord(BuildBeforeGroup);

    /// <summary>The lever the discovery flow's gate paused with before the task type bound the refine flow at refine.</summary>
    public const string DiscoveryGateLeverBeforeRefineBinding =
        "Read the discovery step's answer with coa flow-run show first. Then run coa flow-run resume with --answer pursue to derive the tasks that answer lists, which closes the idea as split once they are derived, or with --answer stop to end the flow run with nothing derived, which closes the idea as concluded. A closed idea cannot be reopened.";

    /// <summary>
    /// The discovery flow as main shipped it before its gate's lever said that a pursue starts a refine flow run on each
    /// derived task: today's, with the gate's lever as it read before.
    /// </summary>
    public static Flow DiscoveryBeforeRefineLever => SoftwareFlows.Discovery with
    {
        Steps =
        [
            .. SoftwareFlows.Discovery.Steps.Select(s => s.SystemStep == CoreSystemSteps.WaitForHuman
                ? s with { Arguments = new Dictionary<string, JsonElement>(s.Arguments) { ["lever"] = JsonSerializer.SerializeToElement(DiscoveryGateLeverBeforeRefineBinding) } }
                : s),
        ],
    };

    /// <summary>The discovery flow as main shipped it before its discover step read the project's decisions and lessons.</summary>
    public static Flow DiscoveryBeforeRecord => BeforeRecord(DiscoveryBeforeRefineLever);

    /// <summary>
    /// The build flow as main shipped it before its review diff step: <see cref="BuildBeforeRecord"/>, with that step taken out
    /// and gates' done transition going straight on to adversarial-review, the step the review diff
    /// step's own done transition targets.
    /// </summary>
    public static Flow BuildBeforeReviewDiff
    {
        get
        {
            Flow build = BuildBeforeRecord;
            FlowStep reviewDiff = build.Step("review-diff") ?? throw new InvalidOperationException("The build flow has no review-diff step.");
            string onward = reviewDiff.Transitions.Single().Target;
            return build with
            {
                Steps =
                [
                    .. build.Steps.Where(s => s.Name != reviewDiff.Name).Select(s => s with
                    {
                        Transitions = [.. s.Transitions.Select(t => t.Target == reviewDiff.Name ? t with { Target = onward } : t)],
                    }),
                ],
            };
        }
    }

    /// <summary>The lever the discovery flow's gate paused with before its endings closed the idea.</summary>
    public const string DiscoveryGateLeverBeforeCloses =
        "Read the discovery step's answer with coa flow-run show first. Then run coa flow-run resume with --answer pursue to derive the tasks that answer lists, or with --answer stop to end the flow run with nothing derived.";

    /// <summary>
    /// The discovery flow as main shipped it before its endings closed the idea, which a store seeded then holds
    /// as its latest discovery version: <see cref="DiscoveryBeforeRecord"/>, with every transition's closing resolution taken out and the
    /// gate's lever as it read before, saying nothing of closing the idea.
    /// </summary>
    public static Flow DiscoveryBeforeCloses => DiscoveryBeforeRecord with
    {
        Steps =
        [
            .. DiscoveryBeforeRecord.Steps.Select(s => s with
            {
                Arguments = s.SystemStep == CoreSystemSteps.WaitForHuman
                    ? new Dictionary<string, JsonElement> { ["lever"] = JsonSerializer.SerializeToElement(DiscoveryGateLeverBeforeCloses) }
                    : s.Arguments,
                Transitions = [.. s.Transitions.Select(t => t with { Closes = null })],
            }),
        ],
    };

    /// <summary>
    /// The discovery flow as main shipped it before a list the derive-parcels step refuses went back to the
    /// discover step: <see cref="DiscoveryBeforeCloses"/>, with the derive step's transition on failed taken out
    /// and the discover step reading no source.
    /// </summary>
    public static Flow DiscoveryBeforeRouteBack => DiscoveryBeforeCloses with
    {
        Steps =
        [
            .. DiscoveryBeforeCloses.Steps.Select(s => s with
            {
                Transitions = [.. s.Transitions.Where(t => !(s.SystemStep == CoreSystemSteps.DeriveParcels && t.Value.GetString() == "failed"))],
                Sources = [],
            }),
        ],
    };

    /// <summary>
    /// The discovery flow as main shipped it before its checkout step: <see cref="DiscoveryBeforeRouteBack"/>,
    /// with that step taken out, so the discover step is first again.
    /// </summary>
    public static Flow DiscoveryBeforeCheckout => DiscoveryBeforeRouteBack with
    {
        Steps = [.. DiscoveryBeforeRouteBack.Steps.Where(s => s.SystemStep != SoftwareSteps.Checkout)],
    };

    /// <summary>
    /// The discovery flow as main shipped it before its transitions to end named the outcomes its
    /// endings record: <see cref="DiscoveryBeforeCheckout"/>, with every transition's outcome taken out,
    /// so each ending records the flow's declared outcome.
    /// </summary>
    public static Flow DiscoveryBeforeOutcomes => DiscoveryBeforeCheckout with
    {
        Steps =
        [
            .. DiscoveryBeforeCheckout.Steps.Select(s => s with
            {
                Transitions = [.. s.Transitions.Select(t => t with { Outcome = null })],
            }),
        ],
    };

    /// <summary>
    /// The discovery flow as main shipped it before its gate: <see cref="DiscoveryBeforeOutcomes"/>, with
    /// the gate taken out and the transitions into it going straight on to the step its pursue answer targets.
    /// </summary>
    public static Flow DiscoveryBeforeGate
    {
        get
        {
            Flow discovery = DiscoveryBeforeOutcomes;
            FlowStep gate = discovery.Step("gate") ?? throw new InvalidOperationException("The discovery flow has no gate step.");
            string onward = gate.Transitions.Single(t => t.Value.GetString() == "pursue").Target;
            return discovery with
            {
                Steps =
                [
                    .. discovery.Steps.Where(s => s.Name != gate.Name).Select(s => s with
                    {
                        Transitions = [.. s.Transitions.Select(t => t.Target == gate.Name ? t with { Target = onward } : t)],
                    }),
                ],
            };
        }
    }

    /// <summary>
    /// The discovery flow as main shipped it before its derive-parcels step named the step it derives from:
    /// <see cref="DiscoveryBeforeGate"/>, with that step's arguments taken out.
    /// </summary>
    public static Flow DiscoveryBeforeDerive => DiscoveryBeforeGate with
    {
        Steps =
        [
            .. DiscoveryBeforeGate.Steps.Select(s => s.SystemStep == CoreSystemSteps.DeriveParcels
                ? s with { Arguments = new Dictionary<string, JsonElement>() }
                : s),
        ],
    };

    /// <summary>
    /// The build flow before it ended at the open pull request: open-pr answered done into a
    /// gated-merge step, which went on to move the task to review.
    /// </summary>
    public static Flow BuildWithGatedMerge
    {
        get
        {
            Flow build = Build;
            FlowStep openPr = build.Step("open-pr") ?? throw new InvalidOperationException("The build flow has no open-pr step.");
            FlowTransition onward = openPr.Transitions.Single();
            FlowStep gatedMerge = new()
            {
                Name = "gated-merge",
                SystemStep = "gated-merge",
                Transitions = [onward with { Value = FlowValue.Of("done") }],
            };
            return build with
            {
                Steps =
                [
                    .. build.Steps.SelectMany<FlowStep, FlowStep>(s => s.Name == "open-pr"
                        ? [s with { Transitions = [onward with { Value = FlowValue.Of("done"), Target = "gated-merge" }] }, gatedMerge]
                        : [s]),
                ],
            };
        }
    }

    /// <summary>
    /// The merge flow as main shipped it before its hold, which a store seeded then holds as its latest
    /// merge version: today's, with the hold taken out, so the gated merge is first again.
    /// </summary>
    public static Flow MergeBeforeHold => SoftwareFlows.Merge with
    {
        Steps = [.. SoftwareFlows.Merge.Steps.Where(s => s.SystemStep != CoreSystemSteps.WaitForHuman)],
    };

    /// <summary>
    /// The merge flow before its rebase lap, written out as that build shipped it rather than
    /// derived from the current one: gated-merge answered merged or pending, and pending waited a
    /// minute and looked again, twenty times.
    /// </summary>
    public static Flow MergeWithoutRebase { get; } = new()
    {
        Name = "merge",
        Accepts = ["task"],
        Outcome = "merged",
        Budget = 1m,
        SpawnCap = 1,
        Follow = new FlowFollow { Outcome = "pr-opened", Flow = "build", DepthCap = 3 },
        Closes = "completed",
        Steps =
        [
            new FlowStep
            {
                Name = "gated-merge",
                SystemStep = "gated-merge",
                Transitions = [On("merged", Flow.End, 120), On("pending", "wait-for-checks", 20)],
            },
            new FlowStep
            {
                Name = "wait-for-checks",
                SystemStep = CoreSystemSteps.Timer,
                Arguments = new Dictionary<string, JsonElement> { ["seconds"] = FlowValue.Of(60) },
                Transitions = [On("done", "gated-merge", 20)],
            },
        ],
    };

    /// <summary>
    /// The review-on-assignment flow as main shipped it before it ran the pull request diff step, written out
    /// as that build shipped it: one step on a task parcel that ran the adversarial reviewer, with no checkout
    /// and no diff, ending on either verdict.
    /// </summary>
    public static Flow ReviewOnAssignmentBeforeDiff { get; } = new()
    {
        Name = "review-on-assignment",
        Accepts = ["task"],
        Outcome = "report-produced",
        Budget = 3m,
        SpawnCap = 2,
        Steps =
        [
            new FlowStep
            {
                Name = "review",
                Agent = "reviewer-adversarial",
                AnswerSchema = "review",
                Transitions = [On("clean", Flow.End, 5), On("not-clean", Flow.End, 5)],
            },
        ],
    };

    /// <summary>
    /// The refine flow as main first shipped it, before its challenge and its person's step, written out
    /// as that build shipped it: the checkout led to the refine step, whose ready ended the flow run with
    /// the flow's outcome and whose not-ready ended it with needs-work, with a budget of 5 and a spawn cap of 3.
    /// </summary>
    public static Flow RefineBeforeChallenge { get; } = new()
    {
        Name = "refine",
        Accepts = ["task"],
        Outcome = "refined",
        Budget = 5m,
        SpawnCap = 3,
        Steps =
        [
            new FlowStep
            {
                Name = "checkout",
                SystemStep = SoftwareSteps.Checkout,
                Transitions = [On("done", "refine", 5)],
            },
            new FlowStep
            {
                Name = "refine",
                Agent = "refine",
                AnswerSchema = "refine",
                Transitions = [On("ready", Flow.End, 5), On("not-ready", Flow.End, 5) with { Outcome = "needs-work" }],
                Fields = ["objective", "criteria", "non-goals"],
                Sources = [new FlowSource { Origin = true }],
            },
        ],
    };

    /// <summary>
    /// Drafts and publishes <paramref name="flow"/> as a project-scope flow of <paramref name="project"/>
    /// in the store, recording the same events the build that shipped it recorded, which knew the
    /// unprefixed software steps as system steps.
    /// </summary>
    public static async Task PublishAsync(IDocumentStore store, string project, Flow flow)
    {
        var definitions = new DefinitionService(store, TimeProvider.System, systemSteps: SystemSteps);
        Definition draft = await definitions.DraftAsync(
            Principal.LocalOwner, DefinitionKind.Flow, DefinitionScope.Project, project, flow.Name,
            Flow.CanonicalJson(flow), flow.Hash, null, CancellationToken.None);
        await definitions.PublishAsync(Principal.LocalOwner, project, draft.Id, CancellationToken.None);
    }

    /// <summary><paramref name="flow"/> with each of the software module's steps named as builds before the prefix named it.</summary>
    public static Flow Unprefixed(Flow flow) => flow with
    {
        Steps =
        [
            .. flow.Steps.Select(s => s.SystemStep is { } step && SoftwareSteps.All.Contains(step)
                ? s with { SystemStep = step[(SoftwareSteps.Module.Length + 1)..] }
                : s),
        ],
    };

    private static FlowTransition On(string verdict, string target, int cap) =>
        new() { Field = "verdict", Value = FlowValue.Of(verdict), VisitCap = cap, Target = target };
}
