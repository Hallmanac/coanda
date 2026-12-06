using Coanda.Core.Parcels;

namespace Coanda.Daemon.Parcels;

/// <summary>
/// What a migration did: the parcel as it stands after it, the version of its type it left, and the version it
/// keeps now, each by its content hash. <see cref="Recorded"/> is false when the parcel already kept the version
/// the project holds now, which records nothing and leaves both hashes the same.
/// </summary>
public sealed record ParcelMigration(Parcel Parcel, string FromTypeHash, string ToTypeHash, bool Recorded);
