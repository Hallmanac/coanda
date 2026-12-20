using Coanda.Daemon.Executors;

namespace Coanda.Tests.Daemon.Executors;

public sealed class FencesTests
{
    [Theory]
    [InlineData("json`")]
    [InlineData("```")]
    [InlineData("json\n```")]
    [InlineData("json\r")]
    [InlineData("json\t")]
    [InlineData("json\u0000")]
    [InlineData("json\u2028")]
    [InlineData("json\u2029")]
    public void A_label_that_could_break_its_own_fence_is_refused(string label)
    {
        ArgumentException refused = Assert.Throws<ArgumentException>(() => Fences.Block("{}", label));
        Assert.Equal("label", refused.ParamName);
    }

    [Theory]
    [InlineData("{}", "", "```\n{}\n```")]
    [InlineData("{}", "json", "```json\n{}\n```")]
    [InlineData("a ``` b", "json", "````json\na ``` b\n````")]
    public void An_accepted_label_follows_the_opening_fence(string value, string label, string block) => Assert.Equal(block, Fences.Block(value, label));

    [Fact]
    public void The_one_argument_block_has_no_label() => Assert.Equal("```\n{}\n```", Fences.Block("{}"));
}
