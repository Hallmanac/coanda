using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Coanda.Core.Flows;

/// <summary>
/// A flow as validated data: the parcel types it accepts, the outcome it declares, a budget and a
/// spawn cap, an optional follow, an optional resolution that closes its parcel when a flow run of it
/// ends, and an ordered list of named steps, the first of which is where a
/// flow run starts. It routes on an answer field equalling a value and a visit count and never
/// computes. Validation takes the set of known system step names as an input, so this type holds no
/// system step catalog and nothing software-specific.
/// </summary>
public sealed record Flow
{
    /// <summary>The target that pauses the flow run.</summary>
    public const string Pause = "pause";

    /// <summary>
    /// The target that ends the flow run with the outcome its transition names, or with the outcome
    /// this flow declares when the transition names none.
    /// </summary>
    public const string End = "end";

    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<string> Accepts { get; init; } = [];
    public string Outcome { get; init; } = string.Empty;

    /// <summary>The most a flow run may cost, in US dollars, the unit the measurement events record per spawn.</summary>
    public decimal Budget { get; init; }

    /// <summary>The most agents a flow run may spawn.</summary>
    public int SpawnCap { get; init; }

    /// <summary>
    /// The outcome this flow follows, with its depth cap, or null when the flow starts only by a
    /// binding, a subscription, or a person. Left out of the content when null, so a flow without
    /// one reads and hashes as it did before follows existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FlowFollow? Follow { get; init; }

    /// <summary>
    /// The resolution a flow run of this flow closes its parcel with when it reaches end, recorded in
    /// the same save as the end and the release, or null when the end leaves the parcel open. A
    /// transition to end that names its own resolution takes precedence over this one. Left
    /// out of the content when null, so a flow without one reads and hashes as it did before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Closes { get; init; }

    public IReadOnlyList<FlowStep> Steps { get; init; } = [];

    /// <summary>Content hash of the flow, computed from its content alone.</summary>
    [JsonIgnore]
    public string Hash => ComputeHash();

    /// <summary>The step a flow run starts at, or null when the flow has no steps.</summary>
    [JsonIgnore]
    public FlowStep? First => Steps.Count == 0 ? null : Steps[0];

    /// <summary>
    /// Every outcome a flow run of this flow may end with: the declared outcome, and each outcome a
    /// transition to end names.
    /// </summary>
    [JsonIgnore]
    public IReadOnlySet<string> EndOutcomes =>
        new HashSet<string>(
            [Outcome, .. Steps.SelectMany(step => step.Transitions).Select(t => t is { Target: End, Outcome: { } named } ? named : null).OfType<string>()],
            StringComparer.Ordinal);

    /// <summary>
    /// Every resolution a flow run of this flow may close its parcel with at its end: the flow's own
    /// closing resolution when it declares one, and each one a transition to end names.
    /// </summary>
    [JsonIgnore]
    public IReadOnlySet<string> ClosingResolutions =>
        new HashSet<string>(
            Steps.SelectMany(step => step.Transitions)
                .Select(t => t is { Target: End, Closes: { } named } ? named : null)
                .Prepend(Closes)
                .OfType<string>(),
            StringComparer.Ordinal);

    /// <summary>
    /// Whether a flow run of this flow may close its parcel at its end, through its own closing
    /// resolution or one a transition to end names. Every decision that treats a flow as closing asks this.
    /// </summary>
    [JsonIgnore]
    public bool MayClose => ClosingResolutions.Count > 0;

    public FlowStep? Step(string name) => Steps.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));

    /// <summary>Whether a name is plain: letters, digits, hyphens, and underscores, and not empty.</summary>
    public static bool IsPlainName([NotNullWhen(true)] string? name) =>
        !string.IsNullOrEmpty(name) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// Refuses a flow that breaks a rule, with a <see cref="DomainException"/> quoting it.
    /// <paramref name="knownSystemSteps"/> is every system step name the caller's catalogs define, and
    /// <paramref name="stepArguments"/>, when given, what each system step's argument schema says of a
    /// step's arguments, asked once the arguments are plain names with scalar values.
    /// </summary>
    public void Validate(IReadOnlySet<string> knownSystemSteps, StepArgumentCheck? stepArguments = null)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new DomainException("A flow needs a name.");
        }

        if (!IsPlainName(Name))
        {
            throw new DomainException(
                $"Flow '{Name}' has a name that is not plain; a flow's name is plain: letters, digits, hyphens, and underscores, and not empty.");
        }

        if (Accepts.Count == 0 || Accepts.Any(string.IsNullOrWhiteSpace))
        {
            throw new DomainException($"Flow '{Name}' needs at least one accepted parcel type.");
        }

        if (string.IsNullOrWhiteSpace(Outcome))
        {
            throw new DomainException($"Flow '{Name}' needs an outcome.");
        }

        if (Budget <= 0)
        {
            throw new DomainException($"Flow '{Name}' needs a budget greater than zero; every flow declares one.");
        }

        if (SpawnCap <= 0)
        {
            throw new DomainException($"Flow '{Name}' needs a spawn cap greater than zero; every flow declares one.");
        }

        if (Follow is not null)
        {
            ValidateFollow(Follow);
        }

        if (Closes is not null && !IsPlainName(Closes))
        {
            throw new DomainException(
                $"Flow '{Name}' closes its parcel with the resolution '{Closes}'; a closing resolution is plain: letters, digits, hyphens, and underscores, and not empty.");
        }

        if (Steps.Count == 0)
        {
            throw new DomainException($"Flow '{Name}' needs at least one step.");
        }

        ValidateStepNames();
        foreach (FlowStep step in Steps)
        {
            if (step.IsGroup)
            {
                ValidateGroup(step);
            }
            else
            {
                ValidateStep(step, knownSystemSteps, stepArguments);
            }
        }
    }

    /// <summary>The most members a group step names.</summary>
    public const int GroupMemberCap = 8;

    /// <summary>
    /// The member of a group's joined result that says whether every member's join field held an equal value
    /// (<see cref="Alike"/>) or not (<see cref="Mixed"/>); no member and no join field takes this name.
    /// </summary>
    public const string Settled = "settled";

    /// <summary>The <see cref="Settled"/> word of a joined result whose members' join fields all held an equal value.</summary>
    public const string Alike = "alike";

    /// <summary>The <see cref="Settled"/> word of a joined result whose members' join fields did not all hold an equal value.</summary>
    public const string Mixed = "mixed";

    /// <summary>The group step that names <paramref name="step"/> among its members, or null when none does.</summary>
    public FlowStep? GroupOf(string step) =>
        Steps.FirstOrDefault(candidate => candidate is { IsGroup: true, Members: { } members }
            && members.Contains(step, StringComparer.Ordinal));

    /// <summary>
    /// The rule the group step <paramref name="group"/> breaks, quoted as a reason, or null when it breaks none. It is
    /// the whole of what makes a group: it names from one to <see cref="GroupMemberCap"/> members and a plain join
    /// field that is not <see cref="Settled"/>, and declares nothing but those and its transitions; each member is a
    /// plain name, unlike every other member's name even by case and neither <see cref="Settled"/> nor the join field,
    /// and names an agent step of this flow that is not the first step, is no group, declares no transition, is the
    /// target of none, belongs to no other group, and declares no step source naming a sibling or its own group.
    /// Validation refuses a flow with it, and a flow run entering a group asks it again, since a flow that arrived
    /// by ledger import was never validated here.
    /// </summary>
    public string? GroupRefusal(string group) =>
        Step(group) is { IsGroup: true } step
            ? GroupRefusal(step)
            : $"Step '{group}' of flow '{Name}' is not a group step.";

    private string? GroupRefusal(FlowStep group)
    {
        string at = $"Group step '{group.Name}' of flow '{Name}'";
        IReadOnlyList<string> members = group.Members ?? [];
        string? declared = group switch
        {
            { Agent: not null } => "an agent",
            { AnswerSchema: not null } => "an answer schema",
            { SystemStep: not null } => "a system step",
            { Arguments.Count: > 0 } => "arguments",
            { Fields.Count: > 0 } => "fields",
            { Sources.Count: > 0 } => "sources",
            _ => null,
        };

        string? broken = (members.Count, group.Join) switch
        {
            (0, _) => $"{at} names no member; a group names from one to {GroupMemberCap} agent steps of its flow as its members.",
            ( > GroupMemberCap, _) => $"{at} names {members.Count} members; a group names at most {GroupMemberCap}.",
            (_, var field) when !IsPlainName(field) => $"{at} joins on the answer field '{field}'; a group's join field is a plain name: letters, digits, hyphens, and underscores, and not empty.",
            (_, Settled) => $"{at} joins on the answer field '{Settled}', which names the member of its joined result that says whether its members agreed, so it is no join field.",
            _ when declared is not null => $"{at} declares {declared}; a group declares only its name, its members, its join field, and its transitions.",
            _ => null,
        };

        if (broken is not null)
        {
            return broken;
        }

        string join = group.Join ?? string.Empty;
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? member in members)
        {
            broken = MemberRefusal(group, at, member, join, members, seen);
            if (broken is not null)
            {
                return broken;
            }
        }

        return null;
    }

    private string? MemberRefusal(FlowStep group, string at, string? member, string join, IReadOnlyList<string> members, Dictionary<string, string> seen)
    {
        if (!IsPlainName(member))
        {
            return $"{at} names the member '{member}'; a member's name is plain: letters, digits, hyphens, and underscores, and not empty.";
        }

        if (!seen.TryAdd(member, member))
        {
            return string.Equals(seen[member], member, StringComparison.Ordinal)
                ? $"{at} names the member '{member}' twice; a group names each member once."
                : $"{at} names the members '{seen[member]}' and '{member}', which differ only by case; no two members of a group do.";
        }

        if (member is Settled || string.Equals(member, join, StringComparison.Ordinal))
        {
            return $"{at} names the member '{member}', which its joined result gives to {(member is Settled ? "the word saying whether its members agreed" : "the shared value of its join field")}; no member takes that name.";
        }

        FlowStep? step = Step(member);
        string? broken = step switch
        {
            null => $"{at} names the member '{member}', which is not a step of the flow; a member is an agent step of the same flow.",
            { IsGroup: true } => $"{at} names the member '{member}', which is itself a group; groups do not nest.",
            { IsAgentStep: false } => $"{at} names the member '{member}', which is not an agent step; a member is an agent step of the same flow.",
            _ when ReferenceEquals(step, First) => $"{at} names the member '{member}', which is the flow's first step; a flow run starts at a step it routes from, and a member routes nowhere.",
            { Transitions.Count: > 0 } => $"{at} names the member '{member}', which declares transitions; a member routes nowhere, and its group's transitions route on the joined result.",
            _ => null,
        };

        if (broken is not null)
        {
            return broken;
        }

        if (Steps.FirstOrDefault(other => other.Transitions.Any(t => string.Equals(t?.Target, member, StringComparison.Ordinal))) is { } targeting)
        {
            return $"{at} names the member '{member}', which a transition of step '{targeting.Name}' targets; a flow run reaches a member only through its group.";
        }

        if (Steps.FirstOrDefault(other => other.IsGroup && !ReferenceEquals(other, group) && (other.Members ?? []).Contains(member, StringComparer.Ordinal)) is { } other)
        {
            return $"{at} names the member '{member}', which group step '{other.Name}' names too; a member belongs to one group.";
        }

        // A member reads a sibling's answer only from an earlier visit, a difference concurrency would change, so it reads none.
        string? named = step?.Sources
            .Where(source => source is { Step: not null } && (source.Flow is null || string.Equals(source.Flow, Name, StringComparison.OrdinalIgnoreCase)))
            .Select(source => source.Step)
            .FirstOrDefault(source => string.Equals(source, group.Name, StringComparison.Ordinal) || members.Contains(source, StringComparer.Ordinal));
        return named is null
            ? null
            : $"{at} names the member '{member}', which declares a step source naming '{named}', {(string.Equals(named, group.Name, StringComparison.Ordinal) ? "its own group" : "a sibling member")}; a member reads neither its siblings nor its group.";
    }

    /// <summary>Refuses a group that breaks a rule of <see cref="GroupRefusal(string)"/>, and holds its transitions to every step's rules.</summary>
    private void ValidateGroup(FlowStep group)
    {
        if (GroupRefusal(group) is { } broken)
        {
            throw new DomainException(broken);
        }

        ValidateTransitions(group);
    }

    private void ValidateFollow(FlowFollow follow)
    {
        if (string.IsNullOrWhiteSpace(follow.Outcome))
        {
            throw new DomainException($"Flow '{Name}' follows an outcome, so its follow needs the outcome's name.");
        }

        if (follow.Flow is not null && !IsPlainName(follow.Flow))
        {
            throw new DomainException(
                $"Flow '{Name}' follows the flow '{follow.Flow}'; a followed flow's name is plain: letters, digits, hyphens, and underscores.");
        }

        if (follow.DepthCap <= 0)
        {
            throw new DomainException(
                $"Flow '{Name}' follows an outcome, so its follow needs a depth cap greater than zero; every composition declares one.");
        }
    }

    private void ValidateStepNames()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (FlowStep? step in Steps)
        {
            // Read content can carry a null element, whatever the annotations say.
            if (step is null)
            {
                throw new DomainException($"Flow '{Name}' has a step that is null; each step is an object naming the step.");
            }

            if (string.IsNullOrWhiteSpace(step.Name))
            {
                throw new DomainException($"Flow '{Name}' has a step with no name.");
            }

            if (step.Name.Equals(Pause, StringComparison.OrdinalIgnoreCase) || step.Name.Equals(End, StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainException($"Flow '{Name}' has a step named '{step.Name}'; pause and end are reserved targets and cannot name a step.");
            }

            if (!seen.Add(step.Name))
            {
                throw new DomainException($"Flow '{Name}' has two steps named '{step.Name}'; step names are unique.");
            }
        }
    }

    private void ValidateStep(FlowStep step, IReadOnlySet<string> knownSystemSteps, StepArgumentCheck? stepArguments)
    {
        bool hasAgent = !string.IsNullOrWhiteSpace(step.Agent);
        bool hasSystemStep = !string.IsNullOrWhiteSpace(step.SystemStep);
        bool hasSchema = !string.IsNullOrWhiteSpace(step.AnswerSchema);

        if (hasAgent == hasSystemStep)
        {
            throw new DomainException(
                $"Step '{step.Name}' of flow '{Name}' must name an agent (an agent step) or a system step, and exactly one of them.");
        }

        if (hasAgent && !hasSchema)
        {
            throw new DomainException($"Agent step '{step.Name}' of flow '{Name}' needs an agent and an answer schema.");
        }

        if (!string.IsNullOrWhiteSpace(step.SystemStep))
        {
            ValidateSystemStep(step, step.SystemStep, knownSystemSteps, stepArguments, hasSchema);
        }
        else if (step.Arguments.Count > 0)
        {
            throw new DomainException($"Agent step '{step.Name}' of flow '{Name}' holds no arguments; only a system step does.");
        }

        ValidateFields(step, hasSystemStep);
        ValidateSources(step, hasSystemStep);

        // A member routes nowhere, so it declares no transition; its group says so (GroupRefusal).
        if (GroupOf(step.Name) is null)
        {
            ValidateTransitions(step);
        }
    }

    private void ValidateTransitions(FlowStep step)
    {
        if (step.Transitions.Count == 0)
        {
            throw new DomainException($"Step '{step.Name}' of flow '{Name}' needs at least one transition.");
        }

        foreach (FlowTransition? transition in step.Transitions)
        {
            // Read content can carry a null element, whatever the annotations say.
            if (transition is null)
            {
                throw new DomainException(
                    $"Step '{step.Name}' of flow '{Name}' has a transition that is null; each transition is an object naming its field, value, visit cap, and target.");
            }

            ValidateTransition(step, transition);
        }
    }

    private void ValidateFields(FlowStep step, bool isSystemStep)
    {
        if (isSystemStep && step.Fields.Count > 0)
        {
            throw new DomainException(
                $"System step '{step.Name}' of flow '{Name}' declares fields; only an agent step declares the fields its context carries.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? field in step.Fields)
        {
            if (!IsPlainName(field))
            {
                throw new DomainException(
                    $"Agent step '{step.Name}' of flow '{Name}' declares the field '{field}'; a field's name is plain: letters, digits, hyphens, and underscores, and not empty.");
            }

            if (!seen.Add(field))
            {
                throw new DomainException(
                    $"Agent step '{step.Name}' of flow '{Name}' declares the field '{field}' twice; a step declares each field once.");
            }
        }
    }

    private void ValidateSources(FlowStep step, bool isSystemStep)
    {
        if (isSystemStep && step.Sources.Count > 0)
        {
            throw new DomainException(
                $"System step '{step.Name}' of flow '{Name}' declares sources; only an agent step declares the sources its context carries.");
        }

        var seenSteps = new HashSet<string>(StringComparer.Ordinal);
        var seenOthers = new HashSet<(string Kind, string First, string Second)>();
        foreach ((FlowSource? source, int position) in step.Sources.Select((source, index) => ((FlowSource?)source, index + 1)))
        {
            string at = $"Agent step '{step.Name}' of flow '{Name}' declares source {position}";

            // Read content can carry a null element, whatever the annotations say.
            (string Kind, string First, string Second) key = source switch
            {
                null => throw new DomainException($"{at} as null; each source is an object naming the step it reads."),
                _ when KindsNamed(source) > 1 => throw new DomainException(
                    $"{at}, which names more than one kind; a source names one of a step, a flow and its step, a type, the origin, the derived parcels, or a session."),
                { Session: { } session } => (
                    "session",
                    PlainSourceName(at, "flow run field", session.FlowRunField ?? string.Empty),
                    PlainSourceName(at, "step field", session.StepField ?? string.Empty)),
                { Type: { } type } => ("type", PlainSourceName(at, "type", type), string.Empty),
                { Origin: true } => ("origin", string.Empty, string.Empty),
                { Derived: true } => ("derived", string.Empty, string.Empty),
                { Flow: { } flow, Step: null } => throw new DomainException(
                    $"{at}, which names the flow '{flow}' and no step; a source naming a flow names the step of it whose latest recording on the parcel its context carries."),
                { Flow: { } flow, Step: { } flowStep } => ("flow", PlainSourceName(at, "flow", flow), PlainSourceName(at, "step", flowStep)),
                { Step: { } name } when !string.IsNullOrWhiteSpace(name) => ("step", name, string.Empty),
                _ => throw new DomainException(
                    $"{at}, which names no kind; a source names a step of the flow (Step), a step of a named flow (Flow and Step), the open parcels of a type (Type), the parcel's origin (Origin true), the parcels this flow run derived (Derived true), or the kept session of an agent step two of the parcel's fields name (Session with FlowRunField and StepField)."),
            };

            ValidateLimit(at, key.Kind, source.Limit);

            if (key.Kind is not "step")
            {
                if (!seenOthers.Add(key))
                {
                    throw new DomainException(key.Kind is "derived"
                        ? $"{at}, which is a second derived source; a step declares the derived source once."
                        : $"{at}, which is the same as an earlier source; a step declares each source once.");
                }

                continue;
            }

            string named = key.First;
            if (Step(named) is null)
            {
                throw new DomainException(
                    $"Agent step '{step.Name}' of flow '{Name}' declares the source step '{named}', which is not a step of the flow.");
            }

            if (string.Equals(named, step.Name, StringComparison.Ordinal))
            {
                throw new DomainException(
                    $"Agent step '{step.Name}' of flow '{Name}' declares itself as a source; a step's own earlier visits are not a source.");
            }

            if (!seenSteps.Add(named))
            {
                throw new DomainException(
                    $"Agent step '{step.Name}' of flow '{Name}' declares the source step '{named}' twice; a step declares each source once.");
            }
        }
    }

    /// <summary>
    /// How many kinds a source names: a step, alone or with its flow, counts as one, and each of a type,
    /// the origin, the derived parcels, and a session as one more when set.
    /// </summary>
    private static int KindsNamed(FlowSource source) =>
        (source.Flow is not null || source.Step is not null ? 1 : 0)
        + (source.Type is not null ? 1 : 0)
        + (source.Origin is not null ? 1 : 0)
        + (source.Derived is not null ? 1 : 0)
        + (source.Session is not null ? 1 : 0);

    /// <summary>A source's declared limit, refused on any kind but a type or the derived parcels, or outside 1 to the ceiling.</summary>
    private static void ValidateLimit(string at, string kind, int? limit)
    {
        switch ((kind, limit))
        {
            case (_, null):
                return;
            case (not ("type" or "derived"), { } declared):
                throw new DomainException(
                    $"{at}, which declares the limit {declared} on a source that is neither a type source nor a derived source; only a type source or a derived source declares how many parcels it lists.");
            case (_, { } declared) when declared is < 1 or > FlowSource.LimitCeiling:
                throw new DomainException(
                    $"{at}, which declares the limit {declared}; a {kind} source's limit is a whole number from 1 to {FlowSource.LimitCeiling}.");
        }
    }

    /// <summary>A name a source of a new kind carries, refused unless it is plain; no other definition is consulted.</summary>
    private static string PlainSourceName(string at, string what, string name) =>
        IsPlainName(name)
            ? name
            : throw new DomainException(
                $"{at} naming the {what} '{name}'; a {what}'s name in a source is plain: letters, digits, hyphens, and underscores, and not empty.");

    private void ValidateSystemStep(FlowStep step, string systemStep, IReadOnlySet<string> knownSystemSteps, StepArgumentCheck? stepArguments, bool hasSchema)
    {
        if (hasSchema)
        {
            throw new DomainException($"System step '{step.Name}' of flow '{Name}' holds no answer schema; only an agent step does.");
        }

        if (!knownSystemSteps.Contains(systemStep))
        {
            throw new DomainException($"Step '{step.Name}' of flow '{Name}' names the system step '{systemStep}', which is not a known system step.");
        }

        foreach ((string argument, JsonElement value) in step.Arguments)
        {
            if (!IsPlainName(argument))
            {
                throw new DomainException(
                    $"Step '{step.Name}' of flow '{Name}' has an argument named '{argument}'; an argument name is plain: letters, digits, hyphens, and underscores.");
            }

            if (!FlowValue.IsAllowed(value))
            {
                throw new DomainException(
                    $"Argument '{argument}' of step '{step.Name}' in flow '{Name}' must be a JSON string, number, or boolean.");
            }
        }

        if (string.Equals(systemStep, CoreSystemSteps.SetField, StringComparison.Ordinal))
        {
            ValidateSetField(step);
        }

        if (stepArguments?.Invoke(systemStep, step.Arguments) is { Count: > 0 } complaints)
        {
            throw new DomainException(
                $"Step '{step.Name}' of flow '{Name}' gives the system step '{systemStep}' arguments its argument schema refuses: {string.Join("; ", complaints)}.");
        }
    }

    /// <summary>
    /// Refuses a set-field step unless it gives its three arguments as strings: <c>from</c> naming an agent step of
    /// this flow, and <c>member</c> and <c>field</c> as plain names. The flow fixes the field the step writes, so it is
    /// checked here, where the flow is written, and no answer can name another.
    /// </summary>
    private void ValidateSetField(FlowStep step)
    {
        string from = SetFieldArgument(step, SetFieldStep.FromArgument);
        if (Step(from) is not { IsAgentStep: true })
        {
            throw new DomainException(
                $"Step '{step.Name}' of flow '{Name}' names '{from}' in its argument '{SetFieldStep.FromArgument}', which is not an agent step of the flow; a set-field step writes a value an agent step of its own flow answered.");
        }

        foreach (string argument in (string[])[SetFieldStep.MemberArgument, SetFieldStep.FieldArgument])
        {
            string name = SetFieldArgument(step, argument);
            if (!IsPlainName(name))
            {
                throw new DomainException(
                    $"Step '{step.Name}' of flow '{Name}' gives its argument '{argument}' as '{name}'; a set-field step's {argument} is a plain name: letters, digits, hyphens, and underscores, and not empty.");
            }
        }
    }

    /// <summary>The string a set-field step gives its argument <paramref name="argument"/>, refused when it gives none or another kind.</summary>
    private string SetFieldArgument(FlowStep step, string argument) =>
        step.Arguments.TryGetValue(argument, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : throw new DomainException(
                $"Step '{step.Name}' of flow '{Name}' names the system step '{CoreSystemSteps.SetField}' and gives no string as its argument '{argument}'; a set-field step gives its '{SetFieldStep.FromArgument}', '{SetFieldStep.MemberArgument}', and '{SetFieldStep.FieldArgument}' arguments as strings.");

    private void ValidateTransition(FlowStep step, FlowTransition transition)
    {
        if (!IsPlainName(transition.Field))
        {
            throw new DomainException(
                $"A transition of step '{step.Name}' in flow '{Name}' has the answer field '{transition.Field}'; an answer field is plain: letters, digits, hyphens, and underscores.");
        }

        if (!FlowValue.IsAllowed(transition.Value))
        {
            throw new DomainException(
                $"The transition of step '{step.Name}' in flow '{Name}' on '{transition.Field}' needs a value that is a JSON string, number, or boolean.");
        }

        if (transition.VisitCap <= 0)
        {
            throw new DomainException(
                $"The transition of step '{step.Name}' in flow '{Name}' on '{transition.Field}' needs a visit cap greater than zero; every transition declares one.");
        }

        bool reachable = transition.Target is Pause or End || Step(transition.Target) is not null;
        if (!reachable)
        {
            throw new DomainException(
                $"The transition of step '{step.Name}' in flow '{Name}' on '{transition.Field}' targets '{transition.Target}', which is not a step of the flow, pause, or end.");
        }

        switch (transition)
        {
            case { Outcome: { } outcome } when string.IsNullOrWhiteSpace(outcome):
                throw new DomainException(
                    $"The transition of step '{step.Name}' in flow '{Name}' on '{transition.Field}' equal to {transition.Value.GetRawText()} names a blank outcome; a transition that names an outcome needs the outcome's name.");
            case { Outcome: { } outcome, Target: not End }:
                throw new DomainException(
                    $"The transition of step '{step.Name}' in flow '{Name}' on '{transition.Field}' equal to {transition.Value.GetRawText()} names the outcome '{outcome}' and targets '{transition.Target}'; only a transition to end names an outcome.");
        }

        switch (transition)
        {
            case { Closes: { } closes } when !IsPlainName(closes):
                throw new DomainException(
                    $"The transition of step '{step.Name}' in flow '{Name}' on '{transition.Field}' equal to {transition.Value.GetRawText()} closes its parcel with the resolution '{closes}'; a closing resolution is plain: letters, digits, hyphens, and underscores, and not empty.");
            case { Closes: { } closes, Target: not End }:
                throw new DomainException(
                    $"The transition of step '{step.Name}' in flow '{Name}' on '{transition.Field}' equal to {transition.Value.GetRawText()} closes its parcel with the resolution '{closes}' and targets '{transition.Target}'; only a transition to end names a closing resolution.");
        }
    }

    private string ComputeHash()
    {
        var canonical = new
        {
            name = Name,
            accepts = Accepts,
            outcome = Outcome,
            budget = Budget,
            spawnCap = SpawnCap,
            steps = Steps.Select(StepNode),
        };
        // A flow without a follow or a closing resolution hashes exactly as it did before either existed.
        JsonNode node = JsonSerializer.SerializeToNode(canonical)
            ?? throw new InvalidOperationException("A flow's canonical form serialized to nothing.");
        if (Follow is not null)
        {
            node["follow"] = JsonSerializer.SerializeToNode(new { outcome = Follow.Outcome, flow = Follow.Flow, depthCap = Follow.DepthCap });
        }

        if (Closes is not null)
        {
            node["closes"] = Closes;
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(node);
        return Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
    }

    /// <summary>
    /// A step's hashed shape; its fields and its sources each join it only when it declares some, and a group's
    /// members and join field only when set, so a step that declares none of them hashes as before they existed.
    /// </summary>
    private static JsonNode StepNode(FlowStep step)
    {
        JsonNode node = JsonSerializer.SerializeToNode(new
        {
            name = step.Name,
            agent = step.Agent,
            answerSchema = step.AnswerSchema,
            systemStep = step.SystemStep,
            arguments = step.Arguments.OrderBy(a => a.Key, StringComparer.Ordinal).ToDictionary(a => a.Key, a => a.Value),
            transitions = new JsonArray([.. step.Transitions.Select(TransitionNode)]),
        }) ?? throw new InvalidOperationException("A step's canonical form serialized to nothing.");
        if (step.Members is not null)
        {
            node["members"] = JsonSerializer.SerializeToNode(step.Members);
        }

        if (step.Join is not null)
        {
            node["join"] = step.Join;
        }

        if (step.Fields.Count > 0)
        {
            node["fields"] = JsonSerializer.SerializeToNode(step.Fields);
        }

        if (step.Sources.Count > 0)
        {
            node["sources"] = new JsonArray([.. step.Sources.Select(SourceNode)]);
        }

        return node;
    }

    /// <summary>
    /// A transition's hashed shape: <c>{ field, value, visitCap, target }</c> as a transition always
    /// hashed, with the outcome and the closing resolution each joining it only when named, so a
    /// transition naming neither hashes as before.
    /// </summary>
    private static JsonNode TransitionNode(FlowTransition transition)
    {
        JsonNode node = JsonSerializer.SerializeToNode(new
        {
            field = transition.Field,
            value = transition.Value,
            visitCap = transition.VisitCap,
            target = transition.Target,
        }) ?? throw new InvalidOperationException("A transition's canonical form serialized to nothing.");
        if (transition.Outcome is not null)
        {
            node["outcome"] = transition.Outcome;
        }

        if (transition.Closes is not null)
        {
            node["closes"] = transition.Closes;
        }

        return node;
    }

    /// <summary>
    /// A source's hashed shape: <c>{ step }</c> as a step source always hashed, with the flow, the type,
    /// the origin, the derived parcels, the limit, and the session joining it only when set, so a flow
    /// whose sources name only steps, or whose type sources declare no limit, or whose sources name no
    /// derived parcels or session, hashes as before.
    /// </summary>
    private static JsonNode? SourceNode(FlowSource? source)
    {
        if (source is null)
        {
            return null;
        }

        JsonNode node = JsonSerializer.SerializeToNode(new { step = source.Step })
            ?? throw new InvalidOperationException("A source's canonical form serialized to nothing.");
        if (source.Flow is not null)
        {
            node["flow"] = source.Flow;
        }

        if (source.Type is not null)
        {
            node["type"] = source.Type;
        }

        if (source.Origin is { } origin)
        {
            node["origin"] = origin;
        }

        if (source.Derived is { } derived)
        {
            node["derived"] = derived;
        }

        if (source.Limit is { } limit)
        {
            node["limit"] = limit;
        }

        if (source.Session is { } session)
        {
            node["session"] = new JsonObject
            {
                ["flowRunField"] = session.FlowRunField,
                ["stepField"] = session.StepField,
            };
        }

        return node;
    }

    // Line feeds on every platform, so the canonical text is byte-identical on every node.
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, NewLine = "\n" };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static string CanonicalJson(Flow flow) => JsonSerializer.Serialize(flow, WriteOptions);

    /// <summary>
    /// Reads a flow from the JSON <see cref="CanonicalJson"/> writes. A property the shape does not
    /// define, such as a condition or an expression on a transition, is refused by name rather than
    /// ignored, so a definition can never carry logic the interpreter would not run.
    /// </summary>
    public static Flow FromJson(string content)
    {
        try
        {
            return JsonSerializer.Deserialize<Flow>(content, ReadOptions)
                ?? throw new DomainException("The content is empty; it cannot be read as a flow.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new DomainException($"The content cannot be read as a flow: {exception.Message}");
        }
    }

    public override string ToString() => $"{Name}@{Hash}";
}
