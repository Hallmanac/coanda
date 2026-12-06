namespace Coanda.Core.Flows;

/// <summary>
/// The arguments of the core's set-field step (<see cref="CoreSystemSteps.SetField"/>), which writes into a field of
/// the flow run's parcel the value a top-level member of an agent step's latest answer holds. The flow fixes all
/// three, so nothing in an answer selects or changes the field the step writes.
/// </summary>
public static class SetFieldStep
{
    /// <summary>The agent step of the same flow whose latest answer the value is read from.</summary>
    public const string FromArgument = "from";

    /// <summary>The top-level member of that answer that holds the value.</summary>
    public const string MemberArgument = "member";

    /// <summary>The field of the flow run's parcel the value is written into.</summary>
    public const string FieldArgument = "field";
}
