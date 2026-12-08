using System.Text.Json;
using System.Text.Json.Nodes;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Projects;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;
using Coanda.Daemon.Projects;

namespace Coanda.Daemon.SystemSteps;

/// <summary>
/// Creates parcels from the list an earlier step of the flow answered. The <c>from</c> argument names that
/// step; its latest recorded answer on the flow run holds a <c>parcels</c> array of
/// <c>{ "type": "...", "title": "..." }</c> entries, and each entry becomes one parcel of that type in the
/// project, at its type's first entry stage, whose stream records a derived-from relation to the flow run's
/// parcel naming the flow run in the save that creates it. An entry may also hold a <c>fields</c> object, whose
/// members name fields of the entry's type and hold values in the form <c>parcel.set-field</c> takes them
/// (<c>{ "text": "..." }</c>, <c>{ "items": ["..."] }</c>, or <c>{ "reference": { "id": "...", "url": "..." } }</c>);
/// a derived parcel is created with those field values, recorded in the same save. An entry may also hold a
/// <c>blockedBy</c> array of the 1-based positions of earlier entries of the same list; its parcel is created blocked
/// by the parcel derived from each, recording one blocked-by relation to each in the same save, so the order a list
/// gives its entries travels as relations. Naming only earlier entries keeps the relations acyclic, and since the
/// entries are created in list order, each blocker exists when its dependent is created. Such a relation holds back
/// the flow bound to a stage the derived parcel later enters, as any blocked-by does, but not a flow bound to the
/// entry stage it is created at, which starts as it would on a parcel blocked by nothing. An entry may also hold a
/// <c>repos</c> array of names of the project's repositories, which its parcel is created holding in its type's tag
/// field (<see cref="ParcelType.TagField"/>), recorded in the same save as one more field-set by the step's principal,
/// after the other values. That set is the one field value not held to the rule a set-field is held to: the tag field
/// is one a module owns, which the step's principal may not set, and <c>repos</c> inside <c>fields</c> stays refused
/// for that reason, but the tag given in <c>repos</c> takes its own path through <see cref="ParcelService"/>, which
/// sets nothing but names that are each exactly one of the project's repository names, compared ordinally. An entry
/// with no <c>repos</c> member, or an empty one, derives a parcel whose tag field holds no value, in a project with
/// several repositories too; which repository a task works in is for the agent that answers to name. Every entry is checked
/// before any is created: its type is one the type version the flow run's parcel recorded may derive, and one the
/// project resolves, its title is one the parcel decider accepts, each of its field values is one the parcel decider
/// would let the step's principal set, its <c>blockedBy</c> names distinct earlier positions, and its <c>repos</c> is
/// an array of distinct names, each exactly one of the project's repository names, given only for a type that marks a
/// tag field (<see cref="CheckRepos"/>), the refusal of it naming the project's repositories or saying it holds none. A list refused
/// creates nothing. When the step has a transition on the verdict <c>failed</c>, a refusal a different list could
/// pass answers <c>failed</c> with a <c>reason</c> naming the step and, for an entry, its position and what refused
/// it, so the flow can send the list back to the step that wrote it; otherwise it pauses the flow run with that
/// reason. Four refusals always pause, since no list fixes them: a <c>from</c> step that has recorded no answer, a
/// parcel that keeps an earlier type version which may not derive the entry's type, a parcel whose type version
/// declares no type it may derive, and an entry naming a type the parcel's type may derive but the project resolves
/// no parcel type of. A failure while the parcels are being created is not a refusal of the list.
/// <para>
/// Each derived parcel records an origin naming the answer it came from (<see cref="OriginOf"/>), so
/// performing the step again on an answer already derived from, after a restart or a resume, reuses the
/// parcels already created, without setting any field or recording any relation on them again, and creates only
/// the missing ones, each blocked by the parcels, found or created, of the positions its entry names. The
/// parcels are created as a Member-role principal named for the flow run (<see cref="PrincipalFor"/>), since
/// <c>parcel.add</c> is open to people only; every read is made as the flow run's own principal. Neither the principal's id nor an origin
/// carries any text from the answer, the repository names included.
/// </para>
/// </summary>
public sealed class DeriveParcelsSystemStep(ParcelService parcels, FlowRunService flowRuns, ProjectService projects) : IFlowSystemStep
{
    public const string FromArgument = "from";

    /// <summary>The answer's member that lists the parcels to derive.</summary>
    public const string ParcelsMember = "parcels";

    /// <summary>The result's member that lists the derived parcels' ids.</summary>
    public const string ParcelIdsMember = "parcelIds";

    /// <summary>An entry's member that holds the values its parcel is created with, by field name.</summary>
    public const string FieldsMember = "fields";

    /// <summary>An entry's member that lists the 1-based positions of the earlier entries whose parcels block its own.</summary>
    public const string BlockedByMember = "blockedBy";

    /// <summary>An entry's member that lists the names of the project's repositories its parcel is created naming in its type's tag field.</summary>
    public const string ReposMember = "repos";

    /// <summary>The most entries one answer may list.</summary>
    public const int MaxEntries = 50;

    public string Name => CoreSystemSteps.DeriveParcels;

    /// <summary>The Member-role principal that creates the parcels the flow run <paramref name="flowRunId"/> derives.</summary>
    public static Principal PrincipalFor(Guid flowRunId) => new($"derive-parcels:{flowRunId}", Role.Member);

    /// <summary>
    /// The origin of the parcel derived from the entry at 1-based <paramref name="position"/> of the answer that
    /// visit <paramref name="visit"/> of step <paramref name="from"/> recorded on the flow run <paramref name="flowRunId"/>.
    /// </summary>
    public static string OriginOf(Guid flowRunId, string from, int visit, int position) =>
        $"derive-parcels:flow-run:{flowRunId}:step:{from}:visit:{visit}:entry:{position}";

    public async ValueTask<SystemStepAnswer> DispatchAsync(SystemStepDispatch request, CancellationToken cancellationToken)
    {
        string from = SystemStepArguments.RequireString(request.Step, FromArgument);
        FlowRun flowRun = await flowRuns.ShowAsync(request.Principal, request.Project, request.FlowRunId, cancellationToken)
            ?? throw new DomainException($"No flow run {Ids.Short(request.FlowRunId)} in project '{request.Project}'.");

        if (FlowRunAnswers.Latest(flowRun, from) is not (JsonElement answer, int visit))
        {
            return Paused(request, from, $"step '{from}' has recorded no answer on flow run {Ids.Short(request.FlowRunId)}.", lever: null);
        }

        if (answer.ValueKind != JsonValueKind.Object
            || !answer.TryGetProperty(ParcelsMember, out JsonElement listed)
            || listed.ValueKind != JsonValueKind.Array)
        {
            return Refused(request, from, new Refusal($"the answer of step '{from}' has no '{ParcelsMember}' array."));
        }

        int count = listed.GetArrayLength();
        if (count > MaxEntries)
        {
            return Refused(request, from, new Refusal($"the answer of step '{from}' lists {count} parcels, and at most {MaxEntries} are derived from one answer."));
        }

        Parcel parcel = await parcels.ShowAsync(request.Principal, request.Project, request.ParcelId, cancellationToken)
            ?? throw new DomainException($"No parcel {Ids.Short(request.ParcelId)} in project '{request.Project}'.");
        ParcelType parcelType = await parcels.TypeVersionAsync(request.Principal, request.Project, parcel.TypeHash, cancellationToken)
            ?? throw new DomainException(
                $"Project '{request.Project}' holds no version {parcel.TypeHash} of parcel type '{parcel.TypeName}', which parcel {Ids.Short(parcel.Id)} recorded.");

        Project project = await projects.ShowAsync(request.Principal, request.Project, cancellationToken)
            ?? throw new DomainException(ProjectService.Unregistered(request.Project));

        List<Entry> entries = [];
        int position = 0;
        foreach (JsonElement listedEntry in listed.EnumerateArray())
        {
            position++;
            (Entry? entry, Refusal? refusal) = await CheckAsync(request, parcelType, project, listedEntry, position, cancellationToken);
            if (refusal is not null)
            {
                return Refused(request, from, refusal with { Reason = $"entry {position} of the answer of step '{from}' {refusal.Reason}" });
            }

            entries.Add(entry ?? throw new InvalidOperationException("An entry the check did not refuse was not returned."));
        }

        Principal creator = PrincipalFor(request.FlowRunId);
        var derivedFrom = new DerivedFrom(request.ParcelId, request.FlowRunId);
        // The parcel of each position so far, whether found by origin or created here, so an entry an earlier
        // performance did not reach is blocked by the parcels that performance created.
        List<Guid> derivedIds = [];
        position = 0;
        foreach (Entry entry in entries)
        {
            position++;
            string origin = OriginOf(request.FlowRunId, from, visit, position);
            Parcel derived = await parcels.FindByOriginAsync(request.Principal, request.Project, origin, cancellationToken)
                ?? await parcels.AddAsync(
                    creator, request.Project, entry.Type.Name, entry.Title, null, origin, derivedFrom, entry.Fields,
                    [.. entry.BlockedBy.Select(blocker => derivedIds[blocker - 1])], entry.Repos, cancellationToken);
            derivedIds.Add(derived.Id);
        }

        JsonArray ids = [.. derivedIds.Select(id => (JsonNode?)id.ToString())];
        return SystemStepAnswer.DoneWith(Name, (FromArgument, from), (ParcelIdsMember, ids));
    }

    /// <summary>
    /// The type, the trimmed title, the field values, and the blocking positions an entry derives, or the refusal of it:
    /// an entry that is not an object with a string <c>type</c> and a string <c>title</c>, a type
    /// <paramref name="parcelType"/> does not list as one it may derive or the project does not resolve, a title the
    /// parcel decider refuses, a <c>fields</c> member <see cref="CheckFields"/> refuses, a <c>blockedBy</c> member
    /// <see cref="CheckBlockedBy"/> refuses for the entry at <paramref name="position"/>, or a <c>repos</c> member
    /// <see cref="CheckRepos"/> refuses against <paramref name="project"/>'s repositories. When
    /// <paramref name="parcelType"/> is an earlier version of a type whose version the project holds now may
    /// derive the entry's type, the refusal says so, since a parcel keeps its type version until it is migrated,
    /// and it carries the lever <see cref="FlowRunLevers.TypeVersionKept"/> in place of a resume no change can
    /// make succeed. That refusal, a refusal because <paramref name="parcelType"/> declares no type it may derive,
    /// and a type the project does not resolve are ones no list fixes (<see cref="Refusal.AnotherListPasses"/>).
    /// </summary>
    private async Task<(Entry? Entry, Refusal? Refusal)> CheckAsync(
        SystemStepDispatch request, ParcelType parcelType, Project project, JsonElement entry, int position, CancellationToken cancellationToken)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            return (null, new Refusal("is not an object."));
        }

        if (!entry.TryGetProperty("type", out JsonElement typeValue) || typeValue.ValueKind != JsonValueKind.String)
        {
            return (null, new Refusal("has no string 'type'."));
        }

        if (!entry.TryGetProperty("title", out JsonElement titleValue) || titleValue.ValueKind != JsonValueKind.String)
        {
            return (null, new Refusal("has no string 'title'."));
        }

        string typeName = typeValue.GetString() ?? string.Empty;
        if (!MayDerive(parcelType, typeName))
        {
            string derives = parcelType.Derives.Count == 0
                ? "declares no type it may derive"
                : $"may derive only {string.Join(", ", parcelType.Derives)}";
            ParcelType? current = await parcels.ResolveTypeAsync(request.Principal, request.Project, parcelType.Name, cancellationToken);
            string refusal = $"names the type '{typeName}', which the flow run's parcel's type '{parcelType.Name}' does not list as one it may derive; it {derives}.";
            return current is not null && current.Hash != parcelType.Hash && MayDerive(current, typeName)
                ? (null, new Refusal(
                    $"{refusal} The parcel keeps version {parcelType.Hash} of its type, so the version {current.Hash} the project holds now, which may derive '{typeName}', does not apply to it until the parcel is migrated onto it; resuming cannot derive from this parcel.",
                    AnotherListPasses: false,
                    FlowRunLevers.TypeVersionKept(parcelType.Name, request.ParcelId)))
                : (null, new Refusal(refusal, AnotherListPasses: parcelType.Derives.Count > 0));
        }

        ParcelType? type = await parcels.ResolveTypeAsync(request.Principal, request.Project, typeName, cancellationToken);
        if (type is null)
        {
            return (null, new Refusal($"names the type '{typeName}', which project '{request.Project}' resolves no parcel type of.", AnotherListPasses: false));
        }

        string title;
        try
        {
            title = ParcelDecider.RequireTitle(titleValue.GetString());
        }
        catch (DomainException refused)
        {
            return (null, new Refusal($"has a title the parcel decider refuses: {refused.Message}"));
        }

        (IReadOnlyList<(string Field, FieldValue Value)> fields, string? fieldRefusal) = CheckFields(request, type, entry);
        if (fieldRefusal is not null)
        {
            return (null, new Refusal(fieldRefusal));
        }

        (IReadOnlyList<int> blockedBy, string? blockedByRefusal) = CheckBlockedBy(entry, position);
        if (blockedByRefusal is not null)
        {
            return (null, new Refusal(blockedByRefusal));
        }

        (IReadOnlyList<string> repos, string? reposRefusal) = CheckRepos(type, project, entry);
        return reposRefusal is null
            ? (new Entry(type, title, fields, blockedBy, repos), null)
            : (null, new Refusal(reposRefusal));
    }

    /// <summary>
    /// The repository names an entry's <c>repos</c> member gives, in the order it lists them, or what refuses it, each
    /// refusal ending with the names of <paramref name="project"/>'s repositories or saying it holds none: a
    /// <c>repos</c> that is not an array of strings, <c>null</c> included; a name that is not exactly one of the
    /// project's repository names, compared ordinally, so that a case variant, a name with white space around it, a
    /// path, and an empty name are refused as an unknown name is, and every name is refused in a project that holds no
    /// repository; a name given twice; or any name when <paramref name="type"/> marks no tag field to hold it. An entry
    /// with no <c>repos</c> member, or an empty one, names no repository, in a project with several repositories too:
    /// which repository a task works in is the discovery agent's to name, not the core's to require.
    /// </summary>
    private static (IReadOnlyList<string> Repos, string? Refusal) CheckRepos(ParcelType type, Project project, JsonElement entry)
    {
        if (!entry.TryGetProperty(ReposMember, out JsonElement listed))
        {
            return ([], null);
        }

        string holds = RepoNames.Describe(project);
        if (listed.ValueKind != JsonValueKind.Array || !listed.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String))
        {
            return ([], $"has a '{ReposMember}' member that is not an array of repository names; {holds}");
        }

        List<string> repos = [];
        foreach (JsonElement item in listed.EnumerateArray())
        {
            string name = item.GetString() ?? string.Empty;
            if (!project.Repos.Any(repo => string.Equals(repo.Name, name, StringComparison.Ordinal)))
            {
                return ([], $"names '{name}' in its '{ReposMember}', which is not exactly the name of one of the project's repositories; {holds}");
            }

            if (repos.Contains(name, StringComparer.Ordinal))
            {
                return ([], $"names the repository '{name}' more than once in its '{ReposMember}'; {holds}");
            }

            repos.Add(name);
        }

        if (repos.Count > 0 && type.TagField is null)
        {
            return ([], $"names a repository in its '{ReposMember}', and its type '{type.Name}' marks no tag field to hold one; {holds}");
        }

        return (repos, null);
    }

    /// <summary>
    /// The 1-based positions of the earlier entries an entry's <c>blockedBy</c> member names, in the order it lists them,
    /// or what refuses it: a <c>blockedBy</c> that is not an array of integers, <c>null</c> included, a position that
    /// is not one of an entry listed before the entry at <paramref name="position"/>, or a position named twice. An
    /// entry with no <c>blockedBy</c> member, or an empty one, is blocked by no entry.
    /// </summary>
    private static (IReadOnlyList<int> BlockedBy, string? Refusal) CheckBlockedBy(JsonElement entry, int position)
    {
        if (!entry.TryGetProperty(BlockedByMember, out JsonElement listed))
        {
            return ([], null);
        }

        if (listed.ValueKind != JsonValueKind.Array
            || !listed.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out _)))
        {
            return ([], $"has a '{BlockedByMember}' member that is not an array of the positions of earlier entries, counting from 1.");
        }

        List<int> blockers = [];
        foreach (JsonElement item in listed.EnumerateArray())
        {
            int blocker = item.GetInt32();
            if (blocker < 1 || blocker >= position)
            {
                string earlier = position == 1
                    ? "the first entry is blocked by no entry of the list."
                    : $"an entry is blocked only by entries listed before it, here 1 to {position - 1}.";
                return ([], $"names {blocker} in its '{BlockedByMember}', which is not the position of an earlier entry; {earlier}");
            }

            if (blockers.Contains(blocker))
            {
                return ([], $"names {blocker} more than once in its '{BlockedByMember}'.");
            }

            blockers.Add(blocker);
        }

        return (blockers, null);
    }

    /// <summary>
    /// The field values an entry's <c>fields</c> member holds, in the order it lists them, or what refuses it: a
    /// <c>fields</c> that is not an object, a field named twice, a value not in the form <see cref="FieldValueOf"/>
    /// reads, or a field and value the parcel decider would refuse the step's principal setting on a parcel of
    /// <paramref name="type"/> (<see cref="ParcelDecider.RequireMaySetField"/>, <see cref="ParcelDecider.RequireFieldValue"/>):
    /// one the type does not declare, one a module owns, or a value not of the field's kind, empty, or past its caps.
    /// An entry with no <c>fields</c> member holds no field values.
    /// </summary>
    private static (IReadOnlyList<(string Field, FieldValue Value)> Fields, string? Refusal) CheckFields(
        SystemStepDispatch request, ParcelType type, JsonElement entry)
    {
        if (!entry.TryGetProperty(FieldsMember, out JsonElement listed))
        {
            return ([], null);
        }

        if (listed.ValueKind != JsonValueKind.Object)
        {
            return ([], $"has a '{FieldsMember}' member that is not an object.");
        }

        Principal creator = PrincipalFor(request.FlowRunId);
        List<(string Field, FieldValue Value)> fields = [];
        foreach (JsonProperty member in listed.EnumerateObject())
        {
            string field = member.Name;
            if (fields.Any(f => string.Equals(f.Field, field, StringComparison.Ordinal)))
            {
                return ([], $"names the field '{field}' more than once in its '{FieldsMember}'.");
            }

            if (FieldValueOf(member.Value) is not { } value)
            {
                return ([], $"has a value for the field '{field}' that is not in the form a field value takes: "
                    + """{"text": "..."}, {"items": ["...", "..."]}, or {"reference": {"id": "...", "url": "..."}}.""");
            }

            try
            {
                ParcelDecider.RequireMaySetField(type, field, creator, underDispatch: false);
                fields.Add(ParcelDecider.RequireFieldValue(type, field, value));
            }
            catch (DomainException refused)
            {
                return ([], $"has a value for the field '{field}' that the parcel decider refuses: {refused.Message}");
            }
        }

        return (fields, null);
    }

    /// <summary>
    /// The field value <paramref name="value"/> holds in the form <c>parcel.set-field</c> takes it, or null when it is
    /// not in that form: an object holding exactly one of <c>text</c>, a string; <c>items</c>, a list of strings; or
    /// <c>reference</c>, an object holding a string <c>id</c> and, when it holds one, a <c>url</c> that is a string
    /// or null, and nothing else. Whether the value suits the field it is given for is the parcel decider's to say.
    /// </summary>
    private static FieldValue? FieldValueOf(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        List<JsonProperty> members = [.. value.EnumerateObject()];
        if (members is not [JsonProperty only])
        {
            return null;
        }

        return (only.Name, only.Value.ValueKind) switch
        {
            ("text", JsonValueKind.String) => FieldValue.OfText(only.Value.GetString() ?? string.Empty),
            ("items", JsonValueKind.Array) when only.Value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) =>
                FieldValue.OfItems([.. only.Value.EnumerateArray().Select(item => item.GetString() ?? string.Empty)]),
            ("reference", JsonValueKind.Object) => ReferenceOf(only.Value),
            _ => null,
        };
    }

    /// <summary>
    /// The reference value <paramref name="reference"/> holds, or null when it holds anything beyond a string <c>id</c>
    /// and a <c>url</c> that is a string or null, or holds either of them twice, or holds no <c>id</c>.
    /// </summary>
    private static FieldValue? ReferenceOf(JsonElement reference)
    {
        List<JsonProperty> members = [.. reference.EnumerateObject()];
        if (members.Count != members.Select(m => m.Name).Distinct(StringComparer.Ordinal).Count())
        {
            return null;
        }

        string? id = null;
        string? url = null;
        foreach (JsonProperty member in members)
        {
            switch (member.Name, member.Value.ValueKind)
            {
                case ("id", JsonValueKind.String):
                    id = member.Value.GetString();
                    break;
                case ("url", JsonValueKind.String):
                    url = member.Value.GetString();
                    break;
                case ("url", JsonValueKind.Null):
                    break;
                default:
                    return null;
            }
        }

        return id is null
            ? null
            : FieldValue.OfReference(id, url);
    }

    /// <summary>
    /// A checked entry: the type and the trimmed title its parcel is created with, the field values it holds, the
    /// 1-based positions of the earlier entries whose parcels block it, and the repository names its type's tag field holds.
    /// </summary>
    private sealed record Entry(
        ParcelType Type, string Title, IReadOnlyList<(string Field, FieldValue Value)> Fields, IReadOnlyList<int> BlockedBy, IReadOnlyList<string> Repos);

    private static bool MayDerive(ParcelType parcelType, string typeName) =>
        parcelType.Derives.Any(derived => DefinitionResolution.SameName(derived, typeName));

    /// <summary>
    /// Why the step refused the list: the <paramref name="Reason"/>, whether a different list could pass
    /// (<paramref name="AnotherListPasses"/>), and the lever a pause carries, or null for
    /// <see cref="FlowRunLevers.AnswerReadAgain"/>.
    /// </summary>
    private sealed record Refusal(string Reason, bool AnotherListPasses = true, string? Lever = null);

    /// <summary>
    /// The answer to <paramref name="refusal"/>: <c>failed</c> with the reason a pause would carry when a different list
    /// could pass and the step routes on <c>failed</c>, and that pause otherwise.
    /// </summary>
    private SystemStepAnswer Refused(SystemStepDispatch request, string from, Refusal refusal) =>
        refusal.AnotherListPasses && SystemStepAnswer.RoutesOn(request.Step, SystemStepAnswer.FailedVerdict)
            ? SystemStepAnswer.FailedWith(Name, ReasonFor(request, refusal.Reason))
            : Paused(request, from, refusal.Reason, refusal.Lever);

    private static SystemStepAnswer.Paused Paused(SystemStepDispatch request, string from, string reason, string? lever) =>
        new(ReasonFor(request, reason), lever ?? FlowRunLevers.AnswerReadAgain(request.Step.Name, from));

    private static string ReasonFor(SystemStepDispatch request, string reason) =>
        $"Step '{request.Step.Name}' could not derive parcels: {reason}";
}
