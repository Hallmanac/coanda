using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Parcels;
using Coanda.Core.Types;

namespace Coanda.Tests.Core;

/// <summary>
/// A parcel type's flow binding names a flow by its plain name, never a module-prefixed one: a type binding a flow
/// whose name is not plain is refused when it is validated, drafted, or imported by a module, quoting the name,
/// unless the node already holds the module's type at the same content hash, and no parcel is created under it.
/// </summary>
public sealed class ParcelTypeFlowBindingNameTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> NotPlain => ["software/build", "build now", "a.b", "build;rm", "build\nnow", "build`now"];

    private static string Refusal(string flow) =>
        $"Parcel type 'task' binds the flow '{flow}' to 'build'; a bound flow's name is plain: letters, digits, hyphens, and underscores.";

    private static ParcelType Binding(string flow) => SoftwareTypes.UnownedTask with { FlowBindings = [new FlowBinding("build", flow)] };

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void A_type_binding_a_flow_whose_name_is_not_plain_is_refused_quoting_the_name(string flow)
    {
        DomainException exception = Assert.Throws<DomainException>(() => Binding(flow).Validate(GateSet.Shipped.Names));
        Assert.Equal(Refusal(flow), exception.Message);
    }

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void Drafting_a_type_binding_a_flow_whose_name_is_not_plain_is_refused(string flow)
    {
        ParcelType type = Binding(flow);

        DomainException exception = Assert.Throws<DomainException>(() => DefinitionDecider.Draft(
            DefinitionKind.ParcelType, type.Name, DefinitionScope.Project, "alpha", 0,
            ParcelType.CanonicalJson(type), type.Hash, null, "brian", Now));
        Assert.Equal(Refusal(flow), exception.Message);
    }

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void A_module_import_bringing_a_type_binding_a_flow_whose_name_is_not_plain_is_refused(string flow)
    {
        DomainException exception = Assert.Throws<DomainException>(
            () => DefinitionDecider.Import(ModuleDefinition.FromParcelType(Binding(flow)), "software", "0.1.0", [], "import", Now));
        Assert.Equal(Refusal(flow), exception.Message);
    }

    [Fact]
    public void A_module_import_of_a_type_the_node_already_holds_at_the_same_hash_records_nothing_whatever_its_binding()
    {
        ModuleDefinition definition = ModuleDefinition.FromParcelType(Binding("software/build"));

        Assert.Null(DefinitionDecider.Import(definition, "software", "0.2.0", [ModuleVersions.Of(definition)], "import", Now));
    }

    [Fact]
    public void A_parcel_is_not_created_under_a_type_whose_flow_binding_is_not_plain()
    {
        DomainException exception = Assert.Throws<DomainException>(
            () => ParcelDecider.Create(Binding("software/build"), GateSet.Shipped, "coanda", "x", null, "brian", Now));
        Assert.Equal(Refusal("software/build"), exception.Message);
    }

    [Theory]
    [InlineData("build")]
    [InlineData("Build-2_x")]
    public void A_type_binding_a_flow_whose_name_is_plain_validates(string flow)
    {
        Binding(flow).Validate(GateSet.Shipped.Names);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\n")]
    public void A_binding_that_names_no_flow_is_still_refused_as_before(string flow)
    {
        DomainException exception = Assert.Throws<DomainException>(() => Binding(flow).Validate(GateSet.Shipped.Names));
        Assert.Equal("Parcel type 'task' binds a flow to 'build' without naming the flow.", exception.Message);
    }
}
