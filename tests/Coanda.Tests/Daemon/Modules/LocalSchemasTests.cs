using Coanda.Core;
using Coanda.Daemon.Modules;

namespace Coanda.Tests.Daemon.Modules;

/// <summary>
/// A schema the reader cannot read is refused with the rule the caller words, and the exception the
/// reader threw goes along as the inner one so its type and stack are not lost; a refused outside
/// reference carries no inner exception.
/// </summary>
public sealed class LocalSchemasTests
{
    [Fact]
    public async Task A_schema_the_reader_cannot_read_keeps_the_readers_exception_as_the_inner_one()
    {
        string? reason = null;

        DomainException refusal = await Assert.ThrowsAsync<DomainException>(() => LocalSchemas.ReadAsync(
            "this is not JSON",
            refused: reference => $"The reference '{reference}' is refused.",
            unreadable: message =>
            {
                reason = message;
                return $"The schema cannot be read: {message}";
            },
            CancellationToken.None));

        Assert.NotNull(reason);
        Assert.Equal($"The schema cannot be read: {reason}", refusal.Message);
        Assert.NotNull(refusal.InnerException);
        Assert.IsNotType<DomainException>(refusal.InnerException);
        Assert.Equal(reason, refusal.InnerException.Message);
    }

    [Fact]
    public async Task A_schema_with_an_outside_reference_is_refused_with_no_inner_exception()
    {
        DomainException refusal = await Assert.ThrowsAsync<DomainException>(() => LocalSchemas.ReadAsync(
            """{ "type": "object", "properties": { "a": { "$ref": "https://example.com/a.json" } } }""",
            refused: reference => $"The reference '{reference}' is refused.",
            unreadable: message => $"The schema cannot be read: {message}",
            CancellationToken.None));

        Assert.Equal("The reference 'https://example.com/a.json' is refused.", refusal.Message);
        Assert.Null(refusal.InnerException);
    }
}
