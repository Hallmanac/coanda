using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Flows;

namespace Coanda.Tests.Core;

/// <summary>
/// A flow's own name is plain, as a followed flow's and a source's flow are, and never module-prefixed: a flow
/// whose name is not is refused when it is validated, drafted, or imported by a module, quoting the name, unless
/// the node already holds the module's flow at the same content hash. A stored flow is never validated again,
/// so one already held still reads.
/// </summary>
public sealed class FlowNameTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> NotPlain => ["software/build", "build now", "a.b", "build;rm", "build\nnow", "build`now"];

    private static string Refusal(string name) =>
        $"Flow '{name}' has a name that is not plain; a flow's name is plain: letters, digits, hyphens, and underscores, and not empty.";

    private static Flow Named(string name) => SoftwareFlows.Build with { Name = name };

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void A_flow_whose_name_is_not_plain_is_refused_quoting_the_name(string name)
    {
        DomainException exception = Assert.Throws<DomainException>(() => Named(name).Validate(ShippedSystemSteps.Names));
        Assert.Equal(Refusal(name), exception.Message);
    }

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void Drafting_a_flow_whose_name_is_not_plain_is_refused(string name)
    {
        Flow flow = Named(name);

        DomainException exception = Assert.Throws<DomainException>(() => DefinitionDecider.Draft(
            DefinitionKind.Flow, name, DefinitionScope.Project, "alpha", 0, Flow.CanonicalJson(flow), flow.Hash, null, "brian", Now,
            knownSystemSteps: ShippedSystemSteps.Names));
        Assert.Equal(Refusal(name), exception.Message);
    }

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void A_module_import_bringing_a_flow_whose_name_is_not_plain_is_refused(string name)
    {
        DomainException exception = Assert.Throws<DomainException>(() => DefinitionDecider.Import(
            ModuleDefinition.FromFlow(Named(name)), "software", "0.1.0", [], "import", Now, knownSystemSteps: ShippedSystemSteps.Names));
        Assert.Equal(Refusal(name), exception.Message);
    }

    [Fact]
    public void A_module_import_of_a_flow_the_node_already_holds_at_the_same_hash_records_nothing_whatever_its_name()
    {
        ModuleDefinition definition = ModuleDefinition.FromFlow(Named("software/build"));

        Assert.Null(DefinitionDecider.Import(
            definition, "software", "0.2.0", [ModuleVersions.Of(definition)], "import", Now, knownSystemSteps: ShippedSystemSteps.Names));
    }

    [Fact]
    public void A_stored_flow_whose_name_is_not_plain_still_reads()
    {
        Flow flow = Named("software/build");

        Assert.Equal("software/build", Flow.FromJson(Flow.CanonicalJson(flow)).Name);
    }

    [Fact]
    public void Every_shipped_flow_has_a_plain_name_and_validates()
    {
        Assert.All(SoftwareFlows.All, flow =>
        {
            Assert.True(Flow.IsPlainName(flow.Name), flow.Name);
            flow.Validate(ShippedSystemSteps.Names);
        });
    }

    [Theory]
    [InlineData("build")]
    [InlineData("Build-2_x")]
    public void A_flow_whose_name_is_plain_validates(string name)
    {
        Named(name).Validate(ShippedSystemSteps.Names);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\n")]
    public void A_flow_with_a_blank_name_is_still_refused_as_needing_a_name(string name)
    {
        DomainException exception = Assert.Throws<DomainException>(() => Named(name).Validate(ShippedSystemSteps.Names));
        Assert.Equal("A flow needs a name.", exception.Message);
    }
}
