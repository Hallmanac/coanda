using Coanda.Core.Parcels;
using Coanda.Daemon.Api.Endpoints;

namespace Coanda.Tests;

/// <summary>
/// The window deliveries the software module's courier trigger creates. Every project a daemon test registers has the
/// software module switched on, so every pause there creates one, closed or still delivering, beside the parcels a test
/// counts; a test that lists a project's parcels after a pause leaves them out through <see cref="Without(IEnumerable{Parcel})"/>.
/// </summary>
public static class CourierParcels
{
    public static List<Parcel> Without(IEnumerable<Parcel> parcels) =>
        [.. parcels.Where(p => p.TypeName != SoftwareTypes.WindowDelivery.Name)];

    public static List<ParcelView> Without(IEnumerable<ParcelView> parcels) =>
        [.. parcels.Where(p => p.Type != SoftwareTypes.WindowDelivery.Name)];
}
