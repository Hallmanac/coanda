using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using NJsonSchema;
using NJsonSchema.References;
using NJsonSchema.Validation;

namespace Coanda.Core.Agents;

/// <summary>
/// Checks an agent's answer against the agent's answer schema. A document that is not JSON, that
/// repeats a member name in any object, or that holds a member name or a string value that cannot be
/// read as text (an unpaired surrogate escape) at any depth, or that is nested deeper than
/// <see cref="MaxDepth"/>, is reported as invalid, not thrown. A
/// schema is read with a reference resolver that cannot leave the document: a reference to a file
/// or a URL is refused rather than followed, so nothing about a schema reads a file or makes a
/// network request, even for content stored without the check a draft makes.
/// </summary>
public static class AnswerValidator
{
    /// <summary>The most schemas kept compiled at once; past it the cache starts over.</summary>
    internal const int CacheLimit = 64;

    /// <summary>
    /// The deepest an answer may nest, counted as System.Text.Json counts depth: the root object or
    /// array is level 1 and each object or array inside another adds one, so 64 levels parse with
    /// default options and 65 do not.
    /// </summary>
    /// <remarks>
    /// The store records an agent's answer three levels down in the flow run's document (the root,
    /// <c>Steps</c>, and the step), and its serializer stops at 64, so its write of an answer nested 62
    /// levels or deeper fails, while the parses in Validate accept up to 64. 32 sits well under that limit, so
    /// a later change to how the flow run's document wraps an answer does not reach it, and it leaves
    /// room many times over above the deepest nesting any shipped answer schema declares, which is 6
    /// (the discovery agent's: the root, <c>parcels</c>, an item, <c>fields</c>, <c>criteria</c>, and its items).
    /// </remarks>
    internal const int MaxDepth = 32;

    private static readonly ConcurrentDictionary<string, JsonSchema> Compiled = new(StringComparer.Ordinal);
    private static readonly Lock Keeping = new();
    private static readonly JsonDocumentOptions UniqueNames = new() { AllowDuplicateProperties = false };

    public static AnswerValidation Validate(AnswerSchema schema, string document)
    {
        ArgumentNullException.ThrowIfNull(schema);
        string text = document ?? string.Empty;

        // System.Text.Json is strict about what JSON is (the validator's own reader accepts
        // comments, single quotes, and bare names), so it decides first.
        try
        {
            using JsonDocument _ = JsonDocument.Parse(text);
        }
        catch (JsonException exception)
        {
            return AnswerValidation.Invalid($"The answer is not a JSON document: {exception.Message}");
        }

        // The validator's reader keeps only the last value of a repeated member name, so the schema
        // would never check the earlier ones. A name repeated in any object, at any depth, is refused
        // here, after the check above so that text that is not JSON keeps that refusal. Names are
        // compared after unescaping and case matters, so "summ\u0061ry" repeats "summary" and
        // "Summary" does not. A name that holds an unpaired surrogate escape cannot be unescaped to
        // be compared, and the parser throws InvalidOperationException for it, not JsonException.
        // That answer is refused too, since the names after it would otherwise go unchecked.
        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(text, UniqueNames);
        }
        catch (JsonException exception)
        {
            return AnswerValidation.Invalid($"The answer repeats a member name: {exception.Message}");
        }
        catch (InvalidOperationException exception)
        {
            return AnswerValidation.Invalid($"The answer holds a member name that cannot be read as text: {exception.Message}");
        }

        // Both parses above accept a string value holding an unpaired surrogate escape, and so does
        // the schema, but nothing can read that value as text: the store's write of the answer would
        // throw. It is refused here, after the refusals above and before the schema, naming where
        // the first such value is in document order and quoting none of it.
        using (parsed)
        {
            if (Unreadable(parsed.RootElement) is { } path)
            {
                return AnswerValidation.Invalid(
                    $"The answer holds a string value that cannot be read as text: the value at #/{path} holds an unpaired surrogate escape");
            }

            // Every parse above and the schema accept an answer nested up to 64 levels, but the store
            // cannot write one nested 62 or more (see MaxDepth). It is refused here, after every other
            // refusal and before the schema, so the agent is told on its retry.
            if (Deeper(parsed.RootElement, 1))
            {
                return AnswerValidation.Invalid(
                    $"The answer is nested too deeply: an answer may nest at most {MaxDepth} levels of objects and arrays, the root counting as level 1");
            }
        }

        ICollection<ValidationError> failures = Read(schema.Document).Validate(text);
        return failures.Count == 0
            ? AnswerValidation.Valid
            : new AnswerValidation([.. failures.SelectMany(Describe)]);
    }

    /// <summary>
    /// Reads a JSON Schema document as the validator does, resolving only references within it, and
    /// keeps nothing of it. A draft or an import checks content through this, so content a caller
    /// sends and the rules then refuse leaves nothing behind. Throws whatever the reader throws for a
    /// document it refuses.
    /// </summary>
    internal static void Check(string document) => Compile(document);

    /// <summary>Whether the compiled form of <paramref name="document"/> is kept for the next answer.</summary>
    internal static bool IsKept(string document) => Compiled.ContainsKey(document);

    /// <summary>The number of compiled schemas kept, never more than <see cref="CacheLimit"/>.</summary>
    internal static int KeptCount => Compiled.Count;

    // Answers are checked against the schemas of agents that run, so the same few texts recur and
    // are kept compiled. The cache is bounded all the same: a long-running daemon whose agents are
    // edited again and again would otherwise keep every version it ever validated an answer with.
    // Once full it starts over, which costs only a recompile of the schemas still in use. A document
    // the reader refuses is kept nothing for.
    private static JsonSchema Read(string document)
    {
        if (Compiled.TryGetValue(document, out JsonSchema? kept))
        {
            return kept;
        }

        JsonSchema compiled = Compile(document);
        lock (Keeping)
        {
            if (Compiled.Count >= CacheLimit)
            {
                Compiled.Clear();
            }

            return Compiled.GetOrAdd(document, compiled);
        }
    }

    private static JsonSchema Compile(string document) =>
        // With no document path the reader resolves no relative or file reference, and the resolver
        // refuses a URL or a file in any case, so this reads nothing but the text in memory and
        // completes synchronously; there is nothing to cancel.
        JsonSchema.FromJsonAsync(
                document,
                documentPath: null,
                schema => new SelfContainedResolver(new JsonSchemaAppender(schema, new DefaultTypeNameGenerator())),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

    // An error inside an array item or a subschema arrives as a ChildSchemaValidationError whose
    // children hold the actual cause. Each child's path is already the full path from the root, so
    // the enclosing line is kept and every child is listed after it, recursively.
    private static IEnumerable<string> Describe(ValidationError error) => error switch
    {
        ChildSchemaValidationError child =>
            [Line(error), .. child.Errors.Values.SelectMany(errors => errors).SelectMany(Describe)],
        _ => [Line(error)],
    };

    private static string Line(ValidationError error) => $"{error.Kind} at {error.Path ?? "#"}";

    // The path of the first string value in document order that cannot be read as text, written as
    // the validator writes a property path ("a.b", "list[1]", "objs[0].c"), or null when there is none.
    // One buffer serves the whole walk: a name or index is appended on the way in and cut back off on
    // the way out, so the walk costs in proportion to the document, not to a name times what lies under it.
    private static string? Unreadable(JsonElement root)
    {
        var path = new StringBuilder();
        return Found(root, path)
            ? path.ToString()
            : null;
    }

    private static bool Found(JsonElement element, StringBuilder path)
    {
        int length = path.Length;
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return !Readable(element);
            case JsonValueKind.Object:
                foreach (JsonProperty member in element.EnumerateObject())
                {
                    if (length > 0)
                    {
                        path.Append('.');
                    }

                    path.Append(member.Name);
                    if (Found(member.Value, path))
                    {
                        return true;
                    }

                    path.Length = length;
                }

                return false;
            case JsonValueKind.Array:
            {
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    path.Append('[').Append(index).Append(']');
                    if (Found(item, path))
                    {
                        return true;
                    }

                    path.Length = length;
                    index++;
                }

                return false;
            }
            default:
                return false;
        }
    }

    // Whether an object or array at or below this element, which sits at the given level, lies past
    // MaxDepth. The walk stops at the first one, and it never goes further down than one level past the
    // bound, since that element is itself past it.
    private static bool Deeper(JsonElement element, int level) => element.ValueKind switch
    {
        JsonValueKind.Object => level > MaxDepth || element.EnumerateObject().Any(member => Deeper(member.Value, level + 1)),
        JsonValueKind.Array => level > MaxDepth || element.EnumerateArray().Any(item => Deeper(item, level + 1)),
        _ => false,
    };

    private static bool Readable(JsonElement value)
    {
        try
        {
            _ = value.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The default resolver with its two ways out of the document closed.</summary>
    private sealed class SelfContainedResolver(JsonSchemaAppender appender) : JsonReferenceResolver(appender)
    {
        public override Task<IJsonReference> ResolveFileReferenceAsync(string filePath, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                $"The answer schema refers to '{filePath}', outside itself; an answer schema resolves only references within its own content.");

        public override Task<IJsonReference> ResolveUrlReferenceAsync(string url, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                $"The answer schema refers to '{url}', outside itself; an answer schema resolves only references within its own content.");
    }
}
