using System.Text.Json;
using Coanda.Core;
using Coanda.Core.FlowRuns;
using Coanda.Core.Flows;
using Coanda.Core.Parcels;
using Coanda.Core.Registry;
using Coanda.Core.Types;
using Coanda.Daemon.FlowRuns;
using Coanda.Daemon.Parcels;

namespace Coanda.Daemon.SystemSteps;

/// <summary>
/// Writes into a field of the flow run's parcel the value an agent step of the same flow answered. The
/// <c>from</c> argument names that agent step, <c>member</c> a top-level member of its latest recorded answer on the
/// flow run, and <c>field</c> the field written; all three are the flow's, so nothing in an answer selects or changes
/// the field. The member's JSON shape is read as the field's declared kind, with no conversion: a string for a text
/// field, an array of strings for a text-list field, and an object holding a string <c>id</c> and, optionally, a
/// string <c>url</c> for a reference field.
/// <para>
/// The value is written through <see cref="ParcelService.SetFieldAsync(Principal, string, Guid, string, FieldValue, CancellationToken)"/>
/// as an Agent-role principal naming the flow run, the <c>from</c> step, and the visit whose answer the value came
/// from (<see cref="SetterFor"/>), with no dispatch, so it passes every check that service makes, against the type
/// version the parcel was created under, and records the existing field-set event. What no answer can fix pauses the
/// flow run: the <c>from</c> step has recorded no answer, the parcel is closed, its type version declares no such
/// field, or a module owns it. What a different answer could fix (no such member, a member not of the field's kind, an
/// empty value, or one past the caps) answers <c>failed</c> with the reason when the step routes on <c>failed</c>, and
/// pauses with the same reason otherwise. No reason quotes the member's value.
/// </para>
/// <para>
/// A field that already holds a value equal to the one the step would write is left alone, so performing the step
/// again after a restart or on a resume records no second field-set.
/// </para>
/// </summary>
public sealed class SetFieldSystemStep(ParcelService parcels, FlowRunService flowRuns) : IFlowSystemStep
{
    /// <summary>The result's member that says whether this performance recorded a field-set.</summary>
    public const string SetMember = "set";

    public string Name => CoreSystemSteps.SetField;

    /// <summary>
    /// The Agent-role principal that writes the value visit <paramref name="visit"/> of step <paramref name="from"/>
    /// answered on the flow run <paramref name="flowRunId"/>; its id is the setter the field-set records.
    /// </summary>
    public static Principal SetterFor(Guid flowRunId, string from, int visit) =>
        new($"set-field:flow-run:{flowRunId}:step:{from}:visit:{visit}", Role.Agent);

    public async ValueTask<SystemStepAnswer> DispatchAsync(SystemStepDispatch request, CancellationToken cancellationToken)
    {
        string from = SystemStepArguments.RequireString(request.Step, SetFieldStep.FromArgument);
        string member = SystemStepArguments.RequireString(request.Step, SetFieldStep.MemberArgument);
        string field = SystemStepArguments.RequireString(request.Step, SetFieldStep.FieldArgument);

        FlowRun flowRun = await flowRuns.ShowAsync(request.Principal, request.Project, request.FlowRunId, cancellationToken)
            ?? throw new DomainException($"No flow run {Ids.Short(request.FlowRunId)} in project '{request.Project}'.");
        if (FlowRunAnswers.Latest(flowRun, from) is not (JsonElement answer, int visit))
        {
            return Paused(
                request, field, $"step '{from}' has recorded no answer on flow run {Ids.Short(request.FlowRunId)}.",
                FlowRunLevers.AnswerReadAgain(request.Step.Name, from));
        }

        Parcel parcel = await parcels.ShowAsync(request.Principal, request.Project, request.ParcelId, cancellationToken)
            ?? throw new DomainException($"No parcel {Ids.Short(request.ParcelId)} in project '{request.Project}'.");
        ParcelType type = await parcels.TypeVersionAsync(request.Principal, request.Project, parcel.TypeHash, cancellationToken)
            ?? throw new DomainException(
                $"Project '{request.Project}' holds no version {parcel.TypeHash} of parcel type '{parcel.TypeName}', which parcel {Ids.Short(parcel.Id)} recorded.");
        Principal setter = SetterFor(request.FlowRunId, from, visit);

        if (Unwritable(type, parcel, field, setter) is { } unwritable)
        {
            return Paused(request, field, unwritable, FlowRunLevers.FieldUnwritable(request.Step.Name, field));
        }

        FieldDeclaration declared = type.Field(field) ?? throw new InvalidOperationException("A writable field is declared.");
        (FieldValue? value, string? refusal) = Read(answer, from, member, declared);
        if (value is null)
        {
            return Refused(request, from, field, refusal ?? string.Empty);
        }

        FieldValue recorded;
        try
        {
            (_, recorded) = ParcelDecider.RequireFieldValue(type, field, value);
        }
        catch (DomainException refused)
        {
            return Refused(request, from, field, $"the parcel decider refuses the value member '{member}' of the answer of step '{from}' holds: {refused.Message}");
        }

        if (parcel.ValueOf(field) is { } held && Same(held, recorded))
        {
            return SystemStepAnswer.DoneWith(Name, (SetFieldStep.FieldArgument, field), (SetMember, false));
        }

        try
        {
            await parcels.SetFieldAsync(setter, request.Project, request.ParcelId, field, recorded, cancellationToken);
        }
        catch (DomainException refused)
        {
            return Paused(request, field, refused.Message, FlowRunLevers.PerformAgain(request.Step.Name));
        }

        return SystemStepAnswer.DoneWith(Name, (SetFieldStep.FieldArgument, field), (SetMember, true));
    }

    /// <summary>
    /// Whether two values a field may hold are equal: of the same kind, holding the same text, the same items in the
    /// same order, or the same reference id and the same URL, where a URL that is absent, empty, or only white space
    /// counts as no URL.
    /// </summary>
    public static bool Same(FieldValue left, FieldValue right) =>
        left.Kind is not null
        && string.Equals(left.Kind, right.Kind, StringComparison.Ordinal)
        && (left, right) switch
        {
            ({ Text: { } a }, { Text: { } b }) => string.Equals(a, b, StringComparison.Ordinal),
            ({ Items: { } a }, { Items: { } b }) => a.SequenceEqual(b, StringComparer.Ordinal),
            ({ Reference: { } a }, { Reference: { } b }) =>
                string.Equals(a.Id, b.Id, StringComparison.Ordinal) && string.Equals(UrlOf(a), UrlOf(b), StringComparison.Ordinal),
            _ => false,
        };

    private static string? UrlOf(FieldReference reference) =>
        string.IsNullOrWhiteSpace(reference.Url)
            ? null
            : reference.Url;

    /// <summary>
    /// What refuses <paramref name="setter"/> writing <paramref name="field"/> of <paramref name="parcel"/> whatever the
    /// answer holds, or null when nothing does: the parcel is closed, <paramref name="type"/>, the version it was
    /// created under, declares no such field, or a module owns the field.
    /// </summary>
    private static string? Unwritable(ParcelType type, Parcel parcel, string field, Principal setter)
    {
        if (parcel.IsClosed)
        {
            return $"parcel {Ids.Short(parcel.Id)} is closed ({parcel.Resolution}); a closed parcel's fields are set by nobody.";
        }

        if (type.Field(field) is null)
        {
            string declares = type.Fields.Count == 0
                ? "it declares none"
                : $"it declares {string.Join(", ", type.Fields.Select(f => f.Name))}";
            return $"version {type.Hash} of parcel type '{type.Name}', which parcel {Ids.Short(parcel.Id)} was created under, declares no field '{field}'; {declares}.";
        }

        try
        {
            ParcelDecider.RequireMaySetField(type, field, setter, underDispatch: false);
            return null;
        }
        catch (DomainException refused)
        {
            return refused.Message;
        }
    }

    /// <summary>
    /// The value member <paramref name="member"/> of <paramref name="answer"/> holds, read as the kind
    /// <paramref name="declared"/> holds, or what refuses it: the answer has no such member, or its JSON shape is not
    /// the one the kind takes. The refusal names the shape found, never the value.
    /// </summary>
    private static (FieldValue? Value, string? Refusal) Read(JsonElement answer, string from, string member, FieldDeclaration declared)
    {
        if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty(member, out JsonElement held))
        {
            return (null, $"the answer of step '{from}' has no member '{member}'.");
        }

        FieldValue? value = declared.Kind switch
        {
            FieldKinds.Text when held.ValueKind == JsonValueKind.String => FieldValue.OfText(held.GetString() ?? string.Empty),
            FieldKinds.TextList when held.ValueKind == JsonValueKind.Array && held.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) =>
                FieldValue.OfItems([.. held.EnumerateArray().Select(item => item.GetString() ?? string.Empty)]),
            FieldKinds.Reference when held.ValueKind == JsonValueKind.Object => ReferenceOf(held),
            _ => null,
        };
        return value is null
            ? (null, $"member '{member}' of the answer of step '{from}' is {ShapeOf(held)}, and field '{declared.Name}' holds {Takes(declared.Kind)}; no value is converted.")
            : (value, null);
    }

    /// <summary>
    /// The reference <paramref name="reference"/> holds, or null unless its only members are a string <c>id</c> and,
    /// optionally, a string <c>url</c>, each at most once.
    /// </summary>
    private static FieldValue? ReferenceOf(JsonElement reference)
    {
        string? id = null;
        string? url = null;
        foreach (JsonProperty property in reference.EnumerateObject())
        {
            switch (property.Name, property.Value.ValueKind)
            {
                case ("id", JsonValueKind.String) when id is null:
                    id = property.Value.GetString() ?? string.Empty;
                    break;
                case ("url", JsonValueKind.String) when url is null:
                    url = property.Value.GetString() ?? string.Empty;
                    break;
                default:
                    return null;
            }
        }

        return id is null
            ? null
            : FieldValue.OfReference(id, url);
    }

    /// <summary>The JSON shape <paramref name="value"/> has, described without any of its content.</summary>
    private static string ShapeOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => "a string",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Null => "null",
        JsonValueKind.Array when value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) => "an array of strings",
        JsonValueKind.Array => "an array holding an item that is not a string",
        JsonValueKind.Object => "an object",
        _ => "not a JSON value",
    };

    /// <summary>What a field of <paramref name="kind"/> holds, and the JSON shape a member takes to set it.</summary>
    private static string Takes(string kind) => kind switch
    {
        FieldKinds.Text => "a text, which a string sets",
        FieldKinds.TextList => "a list of texts, which an array whose every item is a string sets",
        FieldKinds.Reference => "a reference, which an object whose only members are a string 'id' and, optionally, a string 'url' sets",
        _ => $"a value of kind '{kind}'",
    };

    /// <summary>
    /// A refusal a different answer could fix: answered <c>failed</c> with the reason when the step routes on
    /// <c>failed</c>, and a pause with the same reason otherwise.
    /// </summary>
    private SystemStepAnswer Refused(SystemStepDispatch request, string from, string field, string what)
    {
        string reason = Reason(request, field, what);
        return SystemStepAnswer.RoutesOn(request.Step, SystemStepAnswer.FailedVerdict)
            ? SystemStepAnswer.FailedWith(Name, reason)
            : new SystemStepAnswer.Paused(reason, FlowRunLevers.AnswerReadAgain(request.Step.Name, from));
    }

    private static SystemStepAnswer.Paused Paused(SystemStepDispatch request, string field, string what, string lever) =>
        new(Reason(request, field, what), lever);

    private static string Reason(SystemStepDispatch request, string field, string what) =>
        $"Step '{request.Step.Name}' could not set field '{field}' of parcel {Ids.Short(request.ParcelId)}: {what}";
}
