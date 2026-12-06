namespace Coanda.Core.Flows;

/// <summary>
/// What a flow run does next, as the <see cref="Interpreter"/> decides it: go to a named step, pause
/// with a reason, or end carrying the outcome the flow run ends with and any
/// resolution its transition closes the parcel with. The three cases are the only ones;
/// the private constructor closes the hierarchy.
/// </summary>
public abstract record FlowRunMove
{
    private FlowRunMove()
    {
    }

    /// <summary>Enter the step named <paramref name="Step"/>.</summary>
    public sealed record GoTo(string Step) : FlowRunMove;

    /// <summary>Stop and wait for a human; <paramref name="Reason"/> says why.</summary>
    public sealed record Pause(string Reason) : FlowRunMove;

    /// <summary>
    /// The flow run is over and carries <paramref name="Outcome"/>: the one the transition it ended
    /// through names, or the one its flow declares when that transition names none.
    /// <paramref name="Closes"/> is the resolution that transition names for the parcel's close, or
    /// null when it names none and the parcel closes as its flow says.
    /// </summary>
    public sealed record End(string Outcome, string? Closes = null) : FlowRunMove;
}
