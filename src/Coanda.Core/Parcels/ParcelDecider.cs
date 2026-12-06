using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels.Events;
using Coanda.Core.Registry;
using Coanda.Core.Types;

namespace Coanda.Core.Parcels;

/// <summary>
/// The rules of a parcel's lifecycle, as pure decisions: given the type, the current parcel, and
/// an intent, either the event that records it or a <see cref="DomainException"/> quoting the rule.
/// The decider is given the gates the daemon runs; a move or a close runs every gate its type binds to it.
/// A field is set only to a non-empty value of the kind the type declares it, within the caps
/// <see cref="ParcelCaps"/> names, and a title is held to its cap too; a field a module owns
/// only by that module or the owner.
/// A parcel a live flow run holds (running or paused) is closed by nobody and moved only by that flow run.
/// </summary>
public static class ParcelDecider
{
    public static ParcelCreated Create(
        ParcelType type, GateSet gates, string project, string title, string? entryStage, string createdBy, DateTimeOffset now, string? origin = null)
    {
        type.Validate(gates.Names);

        if (string.IsNullOrWhiteSpace(project))
        {
            throw new DomainException("A parcel belongs to a project; none was given.");
        }

        string trimmed = RequireTitle(title);
        string stage = entryStage ?? type.EntryStages[0];
        if (!type.IsEntry(stage))
        {
            throw new DomainException(
                $"Parcel type '{type.Name}' cannot start at '{stage}'; its entry stages are {string.Join(", ", type.EntryStages)}.");
        }

        return new ParcelCreated(Ids.New(), project.Trim(), type.Name, type.Hash, stage, trimmed, createdBy, now, origin);
    }

    /// <summary>
    /// The title a parcel is created with, trimmed: one that is not blank and holds at most
    /// <see cref="ParcelCaps.TitleLength"/> characters once trimmed, or a <see cref="DomainException"/> quoting the rule.
    /// </summary>
    public static string RequireTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new DomainException("A parcel needs a title.");
        }

        string trimmed = title.Trim();
        return trimmed.Length > ParcelCaps.TitleLength
            ? throw new DomainException(
                $"A parcel's title holds at most {ParcelCaps.TitleLength} characters, and the title given is {trimmed.Length} characters long.")
            : trimmed;
    }

    /// <summary>
    /// Moves the parcel. <paramref name="forFlowRun"/> is the flow run the move is made on behalf of, or null for
    /// a move nobody's flow run makes; a parcel a live flow run holds is moved only on behalf of that flow run.
    /// </summary>
    public static ParcelMoved Move(
        ParcelType type, GateSet gates, Parcel parcel, string toStage, string movedBy, DateTimeOffset now, Guid? forFlowRun = null)
    {
        RequireOpen(parcel);
        RequireType(type, parcel);

        if (parcel.LiveFlowRunId is Guid live && live != forFlowRun)
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} is held by flow run {Ids.Short(live)}, and only that flow run moves it; stop flow run {Ids.Short(live)} (flow-run.stop) before moving the parcel.");
        }

        if (type.IsTerminal(toStage))
        {
            throw new DomainException($"Closing a parcel takes a resolution; use close rather than a move to '{toStage}'.");
        }

        if (!type.AllowsMove(parcel.Stage, toStage))
        {
            throw new DomainException(
                $"Parcel type '{type.Name}' does not allow a move from '{parcel.Stage}' to '{toStage}'.");
        }

        foreach (GateBinding binding in type.GatesOn(parcel.Stage, toStage))
        {
            RequirePasses(binding, gates, type, parcel, toStage);
        }

        return new ParcelMoved(parcel.Id, parcel.Stage, toStage, movedBy, now);
    }

    public static ParcelClosed Close(
        ParcelType type, GateSet gates, Parcel parcel, string resolution, string reason, string closedBy, DateTimeOffset now)
    {
        RequireOpen(parcel);
        RequireType(type, parcel);

        if (parcel.LiveFlowRunId is Guid live)
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} is held by flow run {Ids.Short(live)}, and a parcel a live flow run holds is closed by nobody; stop flow run {Ids.Short(live)} (flow-run.stop) before closing the parcel.");
        }

        if (!type.IsResolution(resolution))
        {
            throw new DomainException(
                $"Parcel type '{type.Name}' closes with one of {string.Join(", ", type.Resolutions)}, not '{resolution}'.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainException("Closing a parcel records why; give a reason.");
        }

        foreach (GateBinding binding in type.GatesOn(parcel.Stage, type.TerminalStage))
        {
            RequirePasses(binding, gates, type, parcel, type.TerminalStage);
        }

        return new ParcelClosed(parcel.Id, parcel.Stage, type.TerminalStage, resolution, reason.Trim(), closedBy, now);
    }

    /// <summary>
    /// Moves the parcel onto <paramref name="current"/>, the version of its type the project holds now, or gives
    /// null when the parcel already keeps that version, which records nothing. A closed parcel is migrated by
    /// nobody, and neither is one a live flow run holds. The parcel's current stage must be a stage of
    /// <paramref name="current"/> by name and not its terminal stage, from which an open parcel could only be
    /// closed, and every value the parcel holds in a field <paramref name="current"/> declares must be of the
    /// kind it declares; a value in a field it does not declare is kept and refuses nothing. The gates of the
    /// new version are not run: the parcel stays at its stage.
    /// </summary>
    public static ParcelMigrated? Migrate(ParcelType current, Parcel parcel, string migratedBy, DateTimeOffset now)
    {
        if (parcel.IsClosed)
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} is closed ({parcel.Resolution}); a closed parcel keeps the version of its type it closed under, and nothing migrates it.");
        }

        if (!string.Equals(current.Name, parcel.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException($"Parcel {Ids.Short(parcel.Id)} is a '{parcel.TypeName}', not a '{current.Name}'.");
        }

        string version = $"{current.Name}@{current.Hash}";
        if (string.Equals(current.Hash, parcel.TypeHash, StringComparison.Ordinal))
        {
            return null;
        }

        if (parcel.LiveFlowRunId is Guid live)
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} is held by flow run {Ids.Short(live)}, and a parcel a live flow run holds is migrated by nobody; stop flow run {Ids.Short(live)} (flow-run.stop) before migrating the parcel.");
        }

        if (!current.IsStage(parcel.Stage))
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} is at stage '{parcel.Stage}', which '{version}', the version the project holds now, does not have; its stages are {string.Join(", ", current.Stages)}. A parcel migrates only onto a version that has its current stage by name.");
        }

        if (current.IsTerminal(parcel.Stage))
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} is at stage '{parcel.Stage}', which is the terminal stage of '{version}', the version the project holds now; an open parcel there could only be closed, so it is not migrated.");
        }

        string[] mismatched =
        [
            .. current.Fields
                .Select(f => (Declared: f, Held: parcel.ValueOf(f.Name)))
                .Where(f => f.Held is not null && !string.Equals(f.Held.Kind, f.Declared.Kind, StringComparison.Ordinal))
                .Select(f => $"field '{f.Declared.Name}' holds {(f.Held?.Kind is { } kind ? $"a {Describe(kind)}" : "no one kind of value")}, and the version declares it a {Describe(f.Declared.Kind)}"),
        ];
        return mismatched.Length > 0
            ? throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} holds a value of another kind than '{version}', the version the project holds now, declares its field: {string.Join("; ", mismatched)}. A parcel migrates only onto a version that declares each field it holds a value in with that value's kind.")
            : new ParcelMigrated(parcel.Id, parcel.TypeName, parcel.TypeHash, current.Hash, migratedBy, now);
    }

    /// <summary>
    /// Records a value in one of the parcel's fields, replacing the value it held. The field must be
    /// one the parcel's type version declares, the value must be of the field's kind, and it must not
    /// be empty, so a field that has been set always holds a value. A closed parcel is set by nobody.
    /// </summary>
    public static ParcelFieldSet SetField(
        ParcelType type, Parcel parcel, string field, FieldValue value, string setBy, DateTimeOffset now)
    {
        if (parcel.IsClosed)
        {
            throw new DomainException($"Parcel {Ids.Short(parcel.Id)} is closed ({parcel.Resolution}); a closed parcel's fields are set by nobody.");
        }

        RequireType(type, parcel);
        (string declared, FieldValue recorded) = RequireFieldValue(type, field, value);
        return new ParcelFieldSet(parcel.Id, declared, recorded, setBy, now);
    }

    /// <summary>
    /// The field <paramref name="field"/> names as <paramref name="type"/> declares it, and the value it would record
    /// from <paramref name="value"/>, or a <see cref="DomainException"/> quoting the rule refused: the field must be
    /// one the type version declares, spelled as it declares it, and the value of the field's kind, not empty, and
    /// within <see cref="ParcelCaps"/>. A reference whose URL is blank records no URL. It checks no parcel, so a value
    /// can be checked before the parcel that will hold it is created; <see cref="SetField"/> holds every value to it.
    /// </summary>
    public static (string Field, FieldValue Value) RequireFieldValue(ParcelType type, string field, FieldValue? value)
    {
        FieldDeclaration declared = type.Field(field)
            ?? throw new DomainException(
                $"Parcel type '{type.Name}' declares no field '{field}'; a parcel holds values only in the fields its type declares"
                + (type.Fields.Count == 0 ? ", and it declares none." : $": {string.Join(", ", type.Fields.Select(f => f.Name))}."));

        // A request read from the wire can carry no value at all, whatever the annotations say.
        if (value is null)
        {
            throw new DomainException($"No value was given for field '{declared.Name}'; a field is set to a value of its own kind.");
        }

        if (!string.Equals(value.Kind, declared.Kind, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"Field '{declared.Name}' of a '{type.Name}' holds a {Describe(declared.Kind)}, and the value given is {(value.Kind is null ? "not one kind of value" : $"a {Describe(value.Kind)}")}; a field takes only a value of its own kind.");
        }

        if (IsEmpty(value))
        {
            throw new DomainException(
                $"The value given for field '{declared.Name}' is empty; a field takes no empty value: no text that is empty or only white space, no list without items or with an empty item, and no reference without an identifier.");
        }

        RequireWithinCaps(declared.Name, value);

        FieldValue recorded = value.Reference is { } reference && string.IsNullOrWhiteSpace(reference.Url)
            ? value with { Reference = reference with { Url = null } }
            : value;
        return (declared.Name, recorded);
    }

    /// <summary>
    /// The derived-from relation a parcel being created records, in the same save as <paramref name="created"/>,
    /// to <paramref name="derivedFrom"/>'s parcel. <paramref name="related"/> is that parcel as this node's record
    /// holds it in the project, or null when it holds none, and <paramref name="flowRun"/> the flow run the
    /// relation names as this node's record holds it, or null when it names none or the record holds none.
    /// The relation is held to the rules <see cref="Relate"/> holds any relation to.
    /// </summary>
    public static ParcelRelationRecorded DeriveFrom(
        ParcelCreated created, DerivedFrom derivedFrom, Parcel? related, FlowRun? flowRun, DateTimeOffset now) =>
        Record(Parcel.Create(created), RelationKinds.DerivedFrom, derivedFrom.ParcelId, related, derivedFrom.FlowRunId, flowRun, creating: true, created.CreatedBy, now);

    /// <summary>
    /// A relation of <paramref name="kind"/> that an existing parcel records to <paramref name="relatedParcelId"/>.
    /// <paramref name="related"/> is that parcel as this node's record holds it in the project, or null when it
    /// holds none; <paramref name="flowRun"/> is the flow run <paramref name="flowRunId"/> names as the record
    /// holds it, or null. A derived-from relation is recorded only when its parcel is created
    /// (<see cref="DeriveFrom"/>), so it is refused here.
    /// </summary>
    public static ParcelRelationRecorded Relate(
        Parcel parcel, string? kind, Guid relatedParcelId, Parcel? related, Guid? flowRunId, FlowRun? flowRun, string recordedBy, DateTimeOffset now) =>
        Record(parcel, kind, relatedParcelId, related, flowRunId, flowRun, creating: false, recordedBy, now);

    /// <summary>
    /// The rules every relation is recorded under: a known kind, another parcel than the parcel itself, a
    /// recording parcel that is open, another parcel this node's record holds in the same project, and no
    /// relation of the kind to that parcel already recorded. A derived-from is recorded only at creation and
    /// may name a flow run whose parcel is the parcel derived from; a blocked-by names none. The type's list
    /// of the types it may derive is not read: a module may derive a parcel of its own type from another
    /// module's, and the step that derives parcels is what holds a derived type to the list.
    /// </summary>
    private static ParcelRelationRecorded Record(
        Parcel parcel, string? kind, Guid relatedParcelId, Parcel? related, Guid? flowRunId, FlowRun? flowRun, bool creating, string recordedBy, DateTimeOffset now)
    {
        if (!RelationKinds.IsKnown(kind))
        {
            throw new DomainException(
                $"A relation's kind is one of {string.Join(", ", RelationKinds.All)}, not '{kind}'.");
        }

        if (relatedParcelId == parcel.Id)
        {
            throw new DomainException($"Parcel {Ids.Short(parcel.Id)} cannot record a {kind} relation to itself; a relation names another parcel.");
        }

        switch (kind)
        {
            case RelationKinds.BlockedBy when flowRunId is Guid named:
                throw new DomainException(
                    $"A {RelationKinds.BlockedBy} relation names no flow run, and this one names flow run {Ids.Short(named)}; only a {RelationKinds.DerivedFrom} relation names the flow run that caused it.");
            case RelationKinds.DerivedFrom when !creating:
                throw new DomainException(
                    $"Parcel {Ids.Short(parcel.Id)} already exists, and a {RelationKinds.DerivedFrom} relation is recorded only in the save that creates its parcel.");
        }

        if (parcel.IsClosed)
        {
            throw new DomainException($"Parcel {Ids.Short(parcel.Id)} is closed ({parcel.Resolution}); a closed parcel records no relation.");
        }

        if (related is null || !string.Equals(related.Project, parcel.Project, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"No parcel {Ids.Short(relatedParcelId)} in project '{parcel.Project}' on this node; a relation names a parcel of the same project that this node holds.");
        }

        if (parcel.Relations.Any(r => string.Equals(r.Kind, kind, StringComparison.Ordinal) && r.RelatedParcelId == relatedParcelId))
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} already records a {kind} relation to parcel {Ids.Short(relatedParcelId)}.");
        }

        if (flowRunId is Guid causing)
        {
            if (flowRun is null || flowRun.Id != causing)
            {
                throw new DomainException(
                    $"No flow run {Ids.Short(causing)} in project '{parcel.Project}' on this node; a {RelationKinds.DerivedFrom} relation names a flow run this node holds.");
            }

            if (flowRun.ParcelId != relatedParcelId)
            {
                throw new DomainException(
                    $"Flow run {Ids.Short(causing)} runs on parcel {Ids.Short(flowRun.ParcelId)}, not parcel {Ids.Short(relatedParcelId)}; a {RelationKinds.DerivedFrom} relation names a flow run of the parcel derived from.");
            }
        }

        return new ParcelRelationRecorded(parcel.Id, kind, relatedParcelId, flowRunId, recordedBy, now);
    }

    /// <summary>
    /// Refuses <paramref name="principal"/> setting <paramref name="field"/> under the type version
    /// <paramref name="type"/> unless it may. A field a module owns is set by that module's Module
    /// principal, with or without a dispatch, and by an Owner-role principal; every other caller is
    /// refused it, another module holding a dispatch included. A field no module owns is set by a Module
    /// principal only under a dispatch it names (<paramref name="underDispatch"/>), whose hold the
    /// caller checks, and by every other principal the registry lets through. A field the type does not
    /// declare is left to <see cref="SetField"/> to refuse.
    /// </summary>
    public static void RequireMaySetField(ParcelType type, string field, Principal principal, bool underDispatch)
    {
        if (type.Field(field)?.Owner is { } owner)
        {
            bool allowed = principal.Role switch
            {
                Role.Owner => true,
                Role.Module => string.Equals(principal.Module, owner, StringComparison.Ordinal),
                _ => false,
            };
            if (!allowed)
            {
                throw new DomainException(
                    $"Field '{field}' of a '{type.Name}' is owned by module '{owner}'; it is set by that module and by an Owner-role principal, and {Describe(principal)} is neither.");
            }

            return;
        }

        if (principal.Role == Role.Module && !underDispatch)
        {
            throw new DomainException(
                $"Module '{principal.Module}' sets a parcel's field only by naming a dispatch of one of its own steps that it holds; this set-field named none.");
        }
    }

    private static string Describe(Principal principal) => principal.Role switch
    {
        Role.Module => $"module '{principal.Module}'",
        _ => $"the {principal.Role} principal '{principal.Id}'",
    };

    /// <summary>Refuses a value longer, or a list longer, than <see cref="ParcelCaps"/> allows its kind.</summary>
    private static void RequireWithinCaps(string field, FieldValue value)
    {
        switch (value)
        {
            case { Text: { } text }:
                RequireLength(field, "a text value", text, ParcelCaps.TextLength);
                break;
            case { Items: { } items }:
                if (items.Count > ParcelCaps.ItemCount)
                {
                    throw new DomainException(
                        $"Field '{field}' holds a list of at most {ParcelCaps.ItemCount} items, and the list given holds {items.Count}.");
                }

                foreach (string item in items)
                {
                    RequireLength(field, "list items", item, ParcelCaps.ItemLength);
                }

                break;
            case { Reference: { } reference }:
                RequireLength(field, "a reference id", reference.Id, ParcelCaps.ReferenceIdLength);
                if (reference.Url is { } url && !string.IsNullOrWhiteSpace(url))
                {
                    RequireLength(field, "a reference URL", url, ParcelCaps.ReferenceUrlLength);
                }

                break;
        }
    }

    private static void RequireLength(string field, string what, string value, int cap)
    {
        if (value.Length > cap)
        {
            throw new DomainException(
                $"Field '{field}' takes {what} of at most {cap} characters, and the one given is {value.Length} characters long.");
        }
    }

    private static bool IsEmpty(FieldValue value) => value switch
    {
        { Text: { } text } => string.IsNullOrWhiteSpace(text),
        { Items: { } items } => items.Count == 0 || items.Any(string.IsNullOrWhiteSpace),
        { Reference: { } reference } => string.IsNullOrWhiteSpace(reference.Id),
        _ => true,
    };

    private static string Describe(string kind) => kind switch
    {
        FieldKinds.TextList => "list of text",
        _ => kind,
    };

    /// <summary>
    /// Runs the gate the binding names on the move the binding stands for, which is the move being
    /// made except out of the paused stage, where it is the bound move into the same target.
    /// </summary>
    private static void RequirePasses(GateBinding binding, GateSet gates, ParcelType type, Parcel parcel, string toStage)
    {
        IGate gate = gates.Find(binding.Gate)
            ?? throw new DomainException(
                $"The gate '{binding.Gate}' bound to the move to '{toStage}' is not a gate this daemon runs, so the move is refused.");

        if (gate.Check(parcel, type, binding.From, binding.To) is GateVerdict.Failed failed)
        {
            throw new DomainException($"The gate '{binding.Gate}' refused the move from '{parcel.Stage}' to '{toStage}': {failed.Reason}");
        }
    }

    private static void RequireOpen(Parcel parcel)
    {
        if (parcel.IsClosed)
        {
            throw new DomainException($"Parcel {Ids.Short(parcel.Id)} is closed ({parcel.Resolution}); nothing moves it.");
        }
    }

    private static void RequireType(ParcelType type, Parcel parcel)
    {
        if (!string.Equals(type.Name, parcel.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException($"Parcel {Ids.Short(parcel.Id)} is a '{parcel.TypeName}', not a '{type.Name}'.");
        }

        if (!string.Equals(type.Hash, parcel.TypeHash, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"Parcel {Ids.Short(parcel.Id)} keeps '{parcel.TypeName}@{parcel.TypeHash}', not '{type.Name}@{type.Hash}'.");
        }
    }
}
