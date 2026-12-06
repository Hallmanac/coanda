using System.Text.Json;
using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;

namespace Coanda.Tests.Core;

/// <summary>
/// A flow naming the core's set-field step gives it its three arguments as strings, naming in <c>from</c> an agent
/// step of the same flow and in <c>member</c> and <c>field</c> plain names, or is refused when it is drafted or imported.
/// </summary>
public sealed class SetFieldFlowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static FlowTransition On(string verdict, string target) =>
        new() { Field = "verdict", Value = FlowValue.Of(verdict), VisitCap = 2, Target = target };

    private static Dictionary<string, JsonElement> Arguments(string from = "plan", string member = "summary", string field = "objective") => new()
    {
        [SetFieldStep.FromArgument] = FlowValue.Of(from),
        [SetFieldStep.MemberArgument] = FlowValue.Of(member),
        [SetFieldStep.FieldArgument] = FlowValue.Of(field),
    };

    private static Flow With(IReadOnlyDictionary<string, JsonElement> arguments) => new()
    {
        Name = "keeping",
        Accepts = ["task"],
        Outcome = "kept",
        Budget = 1m,
        SpawnCap = 1,
        Steps =
        [
            new FlowStep { Name = "plan", Agent = "build", AnswerSchema = "build", Transitions = [On("done", "keep")] },
            new FlowStep { Name = "keep", SystemStep = CoreSystemSteps.SetField, Arguments = arguments, Transitions = [On("done", "move"), On("failed", "plan")] },
            new FlowStep
            {
                Name = "move",
                SystemStep = CoreSystemSteps.MoveParcel,
                Arguments = new Dictionary<string, JsonElement> { ["stage"] = FlowValue.Of("build") },
                Transitions = [On("done", Flow.End)],
            },
        ],
    };

    private static Dictionary<string, JsonElement> Without(string argument)
    {
        Dictionary<string, JsonElement> arguments = Arguments();
        arguments.Remove(argument);
        return arguments;
    }

    private static Dictionary<string, JsonElement> Replacing(string argument, JsonElement value)
    {
        Dictionary<string, JsonElement> arguments = Arguments();
        arguments[argument] = value;
        return arguments;
    }

    [Fact]
    public void A_set_field_step_naming_an_agent_step_a_member_and_a_field_is_valid()
    {
        With(Arguments()).Validate(ShippedSystemSteps.Names);
        With(Arguments(member: "kept_value-2", field: "non-goals")).Validate(ShippedSystemSteps.Names);
    }

    public static TheoryData<string, Dictionary<string, JsonElement>, string> Refusals => new()
    {
        { "no from", Without(SetFieldStep.FromArgument), "gives no string as its argument 'from'" },
        { "no member", Without(SetFieldStep.MemberArgument), "gives no string as its argument 'member'" },
        { "no field", Without(SetFieldStep.FieldArgument), "gives no string as its argument 'field'" },
        { "a number for from", Replacing(SetFieldStep.FromArgument, FlowValue.Of(2)), "gives no string as its argument 'from'" },
        { "a boolean for member", Replacing(SetFieldStep.MemberArgument, FlowValue.Of(true)), "gives no string as its argument 'member'" },
        { "a number for field", Replacing(SetFieldStep.FieldArgument, FlowValue.Of(3)), "gives no string as its argument 'field'" },
        { "a nested member", Arguments(member: "result.summary"), "gives its argument 'member' as 'result.summary'; a set-field step's member is a plain name" },
        { "a blank member", Arguments(member: ""), "gives its argument 'member' as ''; a set-field step's member is a plain name" },
        { "a field with a space", Arguments(field: "the objective"), "gives its argument 'field' as 'the objective'; a set-field step's field is a plain name" },
        { "a blank field", Arguments(field: " "), "gives its argument 'field' as ' '; a set-field step's field is a plain name" },
        { "a system step for from", Arguments(from: "move"), "names 'move' in its argument 'from', which is not an agent step of the flow" },
        { "itself for from", Arguments(from: "keep"), "names 'keep' in its argument 'from', which is not an agent step of the flow" },
        { "no step for from", Arguments(from: "elsewhere"), "names 'elsewhere' in its argument 'from', which is not an agent step of the flow" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_set_field_step_with_an_argument_missing_ill_kinded_or_naming_the_wrong_thing_is_refused_naming_the_step_and_argument(
        string _, Dictionary<string, JsonElement> arguments, string expected)
    {
        Flow flow = With(arguments);

        DomainException validated = Assert.Throws<DomainException>(() => flow.Validate(ShippedSystemSteps.Names));
        Assert.StartsWith("Step 'keep' of flow 'keeping' ", validated.Message, StringComparison.Ordinal);
        Assert.Contains(expected, validated.Message, StringComparison.Ordinal);

        DomainException drafted = Assert.Throws<DomainException>(() => DefinitionDecider.Draft(
            DefinitionKind.Flow, flow.Name, DefinitionScope.Project, "alpha", 0, Flow.CanonicalJson(flow), flow.Hash, null, "brian", Now,
            knownSystemSteps: ShippedSystemSteps.Names));
        Assert.Equal(validated.Message, drafted.Message);

        DomainException imported = Assert.Throws<DomainException>(() => DefinitionDecider.Import(
            ModuleDefinition.FromFlow(flow), "evals", "1.0.0", [], "import", Now, knownSystemSteps: ShippedSystemSteps.Names));
        Assert.Equal(validated.Message, imported.Message);
    }

    [Fact]
    public void A_valid_set_field_flow_is_drafted_and_imported()
    {
        Flow flow = With(Arguments());

        DefinitionDecider.Draft(
            DefinitionKind.Flow, flow.Name, DefinitionScope.Project, "alpha", 0, Flow.CanonicalJson(flow), flow.Hash, null, "brian", Now,
            knownSystemSteps: ShippedSystemSteps.Names);
        Assert.NotNull(DefinitionDecider.Import(ModuleDefinition.FromFlow(flow), "evals", "1.0.0", [], "import", Now, knownSystemSteps: ShippedSystemSteps.Names));
    }
}
