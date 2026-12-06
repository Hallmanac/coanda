namespace Coanda.Core.Flows;

/// <summary>
/// The names of the domain-free system steps only the daemon performs. A catalog is names only: what a
/// system step does lives in the daemon, and a flow's validation takes the known names as an input.
/// A step specific to a domain is a module's, named with the module's prefix, and the daemon learns it
/// from the module's describe answer.
/// </summary>
public static class CoreSystemSteps
{
    public const string WaitForHuman = "wait-for-human";
    public const string WaitForExternalEvent = "wait-for-external-event";
    public const string Timer = "timer";
    public const string EmitOutcome = "emit-outcome";
    public const string MoveParcel = "move-parcel";
    public const string DeriveParcels = "derive-parcels";
    public const string DeliverToWindow = "deliver-to-window";
    public const string WaitForDerivedParcels = "wait-for-derived-parcels";
    public const string SetField = "set-field";

    public static readonly IReadOnlyList<string> All =
    [
        WaitForHuman, WaitForExternalEvent, Timer, EmitOutcome, MoveParcel, DeriveParcels, DeliverToWindow, WaitForDerivedParcels, SetField,
    ];
}
