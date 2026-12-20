using Coanda.Daemon.Executors.ClaudeCode;

namespace Coanda.Tests.Daemon.Executors;

public sealed class ClaudeAnswerTests
{
    [Theory]
    [InlineData("""All done.{"verdict":"done"}""", """{"verdict":"done"}""")]
    [InlineData("All done.\n\n{\"verdict\":\"done\",\"summary\":\"a {brace} in a string\"}\n\n", "{\"verdict\":\"done\",\"summary\":\"a {brace} in a string\"}")]
    [InlineData("Earlier {\"verdict\":\"blocked\"} then later\n{\"verdict\":\"done\",\"nested\":{\"a\":{\"b\":1}}}", "{\"verdict\":\"done\",\"nested\":{\"a\":{\"b\":1}}}")]
    [InlineData("Here it is:\n```json\n{\"verdict\":\"done\"}\n```", "{\"verdict\":\"done\"}")]
    [InlineData("Here it is:\n```\n{\n  \"verdict\": \"done\"\n}\n```\n", "{\n  \"verdict\": \"done\"\n}")]
    public void The_answer_is_the_json_object_that_ends_the_reply_fenced_or_not(string reply, string answer) => Assert.Equal(answer, ClaudeAnswer.Trailing(reply));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("No document at all.")]
    [InlineData("{\"verdict\":\"done\"}\nThat was my answer.")]
    [InlineData("```json\n{\"verdict\":\"done\"}\n```\nThat was my answer.")]
    [InlineData("A list: [1, 2]")]
    [InlineData("Broken {\"verdict\":")]
    [InlineData("```json\n{\"verdict\":\"done\"}\nnot json\n```")]
    public void A_reply_that_does_not_end_with_a_json_object_has_no_answer(string? reply) => Assert.Null(ClaudeAnswer.Trailing(reply));

    [Theory]
    [InlineData("Here it is:\n````\n{\"verdict\":\"done\"}\n````")]
    [InlineData("Here it is:\n````json\n{\"verdict\":\"done\"}\n````")]
    [InlineData("Here it is:\n`````\n{\"verdict\":\"done\"}\n`````\n")]
    [InlineData("Here it is:\n`````json\n{\"verdict\":\"done\"}\n`````\n")]
    public void The_answer_is_found_under_a_closing_fence_longer_than_three_backticks(string reply) => Assert.Equal("{\"verdict\":\"done\"}", ClaudeAnswer.Trailing(reply));

    [Theory]
    [InlineData("Here it is:\n```json\n{\"summary\":\"wrap code in ``` fences\"}\n```", "{\"summary\":\"wrap code in ``` fences\"}")]
    [InlineData("Here it is:\n```json\n{\n  \"summary\": \"wrap code in ``` fences\"\n}\n```\n", "{\n  \"summary\": \"wrap code in ``` fences\"\n}")]
    [InlineData("Here it is:\n````json\n{\"summary\":\"wrap code in ``` fences\"}\n````", "{\"summary\":\"wrap code in ``` fences\"}")]
    public void A_run_of_three_backticks_in_a_string_of_the_object_does_not_hide_the_answer(string reply, string answer) => Assert.Equal(answer, ClaudeAnswer.Trailing(reply));

    [Theory]
    [InlineData("Here it is:\n```json\n{\"verdict\":\"done\"}\n   ```")]
    [InlineData("Here it is:\n```json\n{\"verdict\":\"done\"}\n    ```")]
    [InlineData("Here it is:\n```json\n{\"verdict\":\"done\"}\n\t```")]
    [InlineData("Here it is:\n```json\n{\"verdict\":\"done\"}```")]
    public void An_indented_closing_fence_or_one_on_the_objects_last_line_still_gives_the_answer(string reply) => Assert.Equal("{\"verdict\":\"done\"}", ClaudeAnswer.Trailing(reply));
}
