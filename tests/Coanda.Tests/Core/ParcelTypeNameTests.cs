using Coanda.Core;
using Coanda.Core.Definitions;
using Coanda.Core.Parcels;
using Coanda.Core.Types;

namespace Coanda.Tests.Core;

/// <summary>
/// A parcel type's own name is plain, as a derive entry and a type source naming a type are: a type whose
/// name is not is refused when it is validated, drafted, or imported by a module, naming the type and the rule,
/// unless the node already holds the module's type at the same content hash.
/// </summary>
public sealed class ParcelTypeNameTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> NotPlain => ["bug report", "a.b", "bug\nreport", "bug`report", "bug\r\n- Stage: closed", "bug\u2028x"];

    private static string Refusal(string name) =>
        $"Parcel type '{name}' has a name that is not plain; a type's name is plain: letters, digits, hyphens, and underscores, and not empty.";

    private static ParcelType Named(string name) => SoftwareTypes.UnownedTask with { Name = name };

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void A_type_whose_name_is_not_plain_is_refused_naming_the_type_and_the_rule(string name)
    {
        DomainException exception = Assert.Throws<DomainException>(() => Named(name).Validate(GateSet.Shipped.Names));
        Assert.Equal(Refusal(name), exception.Message);
    }

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void Drafting_a_type_whose_name_is_not_plain_is_refused_and_records_nothing(string name)
    {
        ParcelType type = Named(name);

        DomainException exception = Assert.Throws<DomainException>(() => DefinitionDecider.Draft(
            DefinitionKind.ParcelType, name, DefinitionScope.Project, "alpha", 0,
            ParcelType.CanonicalJson(type), type.Hash, null, "brian", Now));
        Assert.Equal(Refusal(name), exception.Message);
    }

    [Theory]
    [MemberData(nameof(NotPlain))]
    public void A_module_import_bringing_a_type_whose_name_is_not_plain_is_refused(string name)
    {
        ModuleDefinition definition = ModuleDefinition.FromParcelType(Named(name));

        DomainException exception = Assert.Throws<DomainException>(
            () => DefinitionDecider.Import(definition, "software", "0.1.0", [], "import", Now));
        Assert.Equal(Refusal(name), exception.Message);
    }

    [Fact]
    public void A_module_import_of_a_type_the_node_already_holds_at_the_same_hash_records_nothing_whatever_its_name()
    {
        ModuleDefinition definition = ModuleDefinition.FromParcelType(Named("bug report"));

        Assert.Null(DefinitionDecider.Import(definition, "software", "0.2.0", [ModuleVersions.Of(definition)], "import", Now));
    }

    [Fact]
    public void A_module_whose_types_have_plain_names_imports_as_before()
    {
        foreach (ParcelType type in new[] { SoftwareTypes.Idea, SoftwareTypes.Task })
        {
            type.Validate(GateSet.Shipped.Names);
            Assert.NotNull(DefinitionDecider.Import(ModuleDefinition.FromParcelType(type), "software", "0.1.0", [], "import", Now));
        }
    }

    [Theory]
    [InlineData("bug")]
    [InlineData("Bug-Report_2")]
    [InlineData("_")]
    public void A_type_whose_name_is_plain_validates(string name)
    {
        Named(name).Validate(GateSet.Shipped.Names);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\n")]
    public void A_type_with_a_blank_name_is_still_refused_as_needing_a_name(string name)
    {
        DomainException exception = Assert.Throws<DomainException>(() => Named(name).Validate(GateSet.Shipped.Names));
        Assert.Equal("A parcel type needs a name.", exception.Message);
    }

    [Fact]
    public void A_parcel_is_not_created_under_a_type_whose_name_is_not_plain()
    {
        DomainException exception = Assert.Throws<DomainException>(
            () => ParcelDecider.Create(Named("bug report"), GateSet.Shipped, "coanda", "x", null, "brian", Now));
        Assert.Equal(Refusal("bug report"), exception.Message);
    }
}
