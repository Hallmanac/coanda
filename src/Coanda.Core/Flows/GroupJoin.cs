using System.Text.Json;

namespace Coanda.Core.Flows;

/// <summary>
/// What <see cref="Interpreter.Join"/> makes of a group visit's answers: the joined <see cref="Result"/> its
/// transitions route on, or the <see cref="Refusal"/> naming the member whose answer joins nothing. Exactly one is set.
/// </summary>
public sealed record GroupJoin(JsonElement? Result, string? Refusal)
{
    public static GroupJoin Joined(JsonElement result) => new(result, null);

    public static GroupJoin Refused(string refusal) => new(null, refusal);
}
