using Coanda.Core.FlowRuns;
using Coanda.Core.Parcels;
using Coanda.Core.Types;

namespace Coanda.Daemon.Api.Endpoints;

public sealed record ParcelAddRequest(string Project, string Type, string Title, string? Stage);

public sealed record ParcelMoveRequest(string Project, Guid ParcelId, string To);

public sealed record ParcelCloseRequest(string Project, Guid ParcelId, string Resolution, string Reason);

public sealed record ParcelClaimRequest(string Project, Guid ParcelId);

/// <summary>Moves the parcel onto the version of its type the project holds now.</summary>
public sealed record ParcelMigrateRequest(string Project, Guid ParcelId);

/// <summary>
/// What a migration did: the parcel as it stands after it, its type, the content hash of the version it left, and
/// that of the version it keeps now. <see cref="Migrated"/> is false when the parcel already kept the version the
/// project holds now, which records nothing and gives the same hash for both.
/// </summary>
public sealed record ParcelMigrateResult(ParcelView Parcel, string Type, string FromTypeHash, string ToTypeHash, bool Migrated);

/// <summary>
/// A relation of <see cref="Kind"/> the parcel <see cref="ParcelId"/> records to <see cref="RelatedParcelId"/>,
/// another parcel of the project. It names no flow run: a person records a blocked-by, which names none.
/// </summary>
public sealed record ParcelRelateRequest(string Project, Guid ParcelId, string Kind, Guid RelatedParcelId);

/// <summary>
/// A value for one of a parcel's fields: exactly one of its text, its items, and its reference, the one
/// the field's kind names. <see cref="Dispatch"/> names the dispatch the value is set under, by its flow
/// run and its id; a module's set-field must name one it holds, and any other caller may leave it out.
/// </summary>
public sealed record ParcelSetFieldRequest(string Project, Guid ParcelId, string Field, FieldValue Value, NamedDispatch? Dispatch = null);

/// <summary>A field the parcel's type version declares, with the value the parcel holds in it, or null when it holds none.</summary>
public sealed record ParcelFieldView(string Name, string Kind, FieldValue? Value);

public sealed record ParcelView(
    Guid Id,
    string Project,
    string Type,
    string TypeHash,
    string Stage,
    string Title,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Resolution,
    string? CloseReason,
    Guid? LiveFlowRunId,
    IReadOnlyList<ParcelFieldView> Fields,
    IReadOnlyList<ParcelRelation> Relations,
    string? Origin)
{
    /// <summary>
    /// The parcel as the API shows it, with every field <paramref name="type"/> declares, the version
    /// the parcel keeps. With no type to read, it shows no fields, which only a parcel whose
    /// type version the node no longer holds can come to. It carries every relation the parcel records,
    /// in the order they were recorded, and its origin: the recorded text of what created it, or null when
    /// a person's add did.
    /// </summary>
    public static ParcelView From(Parcel parcel, ParcelType? type) => new(
        parcel.Id, parcel.Project, parcel.TypeName, parcel.TypeHash, parcel.Stage, parcel.Title,
        parcel.CreatedBy, parcel.CreatedAt, parcel.UpdatedAt, parcel.Resolution, parcel.CloseReason, parcel.LiveFlowRunId,
        [.. (type?.Fields ?? []).Select(f => new ParcelFieldView(f.Name, f.Kind, parcel.ValueOf(f.Name)))],
        parcel.Relations,
        parcel.Origin);
}
