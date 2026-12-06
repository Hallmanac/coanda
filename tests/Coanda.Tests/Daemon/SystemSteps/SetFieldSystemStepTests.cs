using Coanda.Core.Parcels;
using Coanda.Daemon.SystemSteps;

namespace Coanda.Tests.Daemon.SystemSteps;

/// <summary>When the set-field step counts the value a field holds as the one it would write, and so writes nothing.</summary>
public sealed class SetFieldSystemStepTests
{
    public static TheoryData<FieldValue, FieldValue> Equal => new()
    {
        { FieldValue.OfText("Same."), FieldValue.OfText("Same.") },
        { FieldValue.OfItems("One.", "Two."), FieldValue.OfItems("One.", "Two.") },
        { FieldValue.OfReference("42", "https://example.com/42"), FieldValue.OfReference("42", "https://example.com/42") },
        { FieldValue.OfReference("42"), FieldValue.OfReference("42", "") },
        { FieldValue.OfReference("42", "  "), FieldValue.OfReference("42") },
    };

    public static TheoryData<FieldValue, FieldValue> Unequal => new()
    {
        { FieldValue.OfText("Same."), FieldValue.OfText("same.") },
        { FieldValue.OfText("One."), FieldValue.OfItems("One.") },
        { FieldValue.OfItems("One.", "Two."), FieldValue.OfItems("Two.", "One.") },
        { FieldValue.OfItems("One."), FieldValue.OfItems("One.", "One.") },
        { FieldValue.OfReference("42"), FieldValue.OfReference("43") },
        { FieldValue.OfReference("42"), FieldValue.OfReference("42", "https://example.com/42") },
        { FieldValue.OfReference("42", "https://example.com/42"), FieldValue.OfReference("42", "https://example.com/43") },
        { FieldValue.OfReference("42"), FieldValue.OfText("42") },
    };

    [Theory]
    [MemberData(nameof(Equal))]
    public void Values_of_one_kind_holding_the_same_content_are_the_same(FieldValue left, FieldValue right)
    {
        Assert.True(SetFieldSystemStep.Same(left, right));
        Assert.True(SetFieldSystemStep.Same(right, left));
    }

    [Theory]
    [MemberData(nameof(Unequal))]
    public void Values_of_another_kind_or_holding_other_content_are_not_the_same(FieldValue left, FieldValue right)
    {
        Assert.False(SetFieldSystemStep.Same(left, right));
        Assert.False(SetFieldSystemStep.Same(right, left));
    }
}
