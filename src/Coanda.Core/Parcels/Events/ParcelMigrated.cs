namespace Coanda.Core.Parcels.Events;

/// <summary>
/// A person moved an open parcel of type <see cref="TypeName"/> from the version of its type it kept,
/// <see cref="FromTypeHash"/>, onto the version the project held then, <see cref="ToTypeHash"/>. The parcel's
/// stage, fields, relations, claims, and resolution are left as they were; only the version it keeps changes.
/// </summary>
public sealed record ParcelMigrated(
    Guid ParcelId,
    string TypeName,
    string FromTypeHash,
    string ToTypeHash,
    string MigratedBy,
    DateTimeOffset MigratedAt);
