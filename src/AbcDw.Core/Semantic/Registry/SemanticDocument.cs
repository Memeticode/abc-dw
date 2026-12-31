using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AbcDw.Semantic;

/// <summary>
/// A definition or a mapping of the semantic layer as text: the one way it is written when it
/// is saved, kept in its history, or handed to another environment.
/// </summary>
/// <remarks>
/// <para>
/// The text is JSON, written the same way every time: the same definition always gives the
/// same text, line for line, so two revisions can be set against each other. A name or a
/// description that is not given is left out, and an expression says which of its five
/// kinds of piece each piece is.
/// </para>
/// <para>
/// Reading takes only what writing gives. A text that says something a definition cannot say,
/// or leaves out what it must say, is refused. What is read still has to pass its own
/// <c>Check</c>: reading tells that the text is a definition, not that the definition holds.
/// </para>
/// <para>
/// An expression is written as its tree. For a person it can be written as the line of text
/// <see cref="ExpressionText"/> gives instead, and reading takes either: a definition that was
/// typed says <c>"filter": "equals(status, \"open\")"</c>, and what is saved is the tree.
/// </para>
/// <para>
/// A population is written with its two IDs, <c>singularId</c> and <c>pluralId</c>, and with
/// its fields in lists that say which they are: <c>entityAttributeFields</c>,
/// <c>entityRelationFields</c>, and <c>entityPopulationFields</c> for what is known of each
/// entity, and <c>populationSegmentFields</c>, <c>populationSubsetFields</c>, and
/// <c>populationAttributeFields</c> for what is known of all of them together. The list of
/// subsets is left out where there is none, as a name that is not given is.
/// </para>
/// </remarks>
public static class SemanticDocument
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false), new PopulationRefByItsId() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AsADefinitionSaysIt } },
    };

    /// <summary>The same, with an expression read from its tree or from its line of text, and written as the line.</summary>
    private static readonly JsonSerializerOptions WithExpressionsAsText = new(Options) { Converters = { new ExpressionAsText() } };

    /// <summary>Writes a definition or a mapping as text.</summary>
    public static string Write(Population population) => JsonSerializer.Serialize(population, Options);

    /// <summary>
    /// Writes a population for a person to read: as <see cref="Write(Population)"/> does, but
    /// with each expression it carries as the line of text <see cref="ExpressionText"/> gives.
    /// This is not what is saved.
    /// </summary>
    public static string WriteForReading(Population population) => JsonSerializer.Serialize(population, WithExpressionsAsText);

    /// <summary>Writes a reference to a population: <c>{"population": "calls"}</c>, by its plural ID.</summary>
    public static string Write(PopulationRef reference) => JsonSerializer.Serialize(reference, Options);

    /// <inheritdoc cref="Write(Population)"/>
    public static string Write(PopulationMapping mapping) => JsonSerializer.Serialize(mapping, Options);

    /// <summary>
    /// Writes a population as it was kept for a person to read: every word of it as it was
    /// written, with each expression it carries as the line of text <see cref="ExpressionText"/>
    /// gives. It is for what the history of a population holds, which is shown as it was
    /// written also where a population is no longer written that way: nothing of it is read
    /// as a population is read now.
    /// </summary>
    /// <param name="document">The text that was kept.</param>
    /// <exception cref="ArgumentException">The text is no JSON.</exception>
    public static string WriteAsKeptForReading(string document)
    {
        ArgumentNullException.ThrowIfNull(document);
        try
        {
            return AsLines(JsonNode.Parse(document))?.ToJsonString(Options) ?? "null";
        }
        catch (JsonException refusal)
        {
            throw new ArgumentException($"The text is not what was kept of a population. {refusal.Message}");
        }

        // An expression is an object that says which piece it is. One that no longer reads as an expression stays as it is.
        static JsonNode? AsLines(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject piece when piece["piece"] is JsonValue:
                    try
                    {
                        return JsonValue.Create(ExpressionText.Write(ReadExpression(JsonSerializer.SerializeToElement(piece))));
                    }
                    catch (ArgumentException)
                    {
                        return piece.DeepClone();
                    }

                case JsonObject said:
                    return new JsonObject(said.Select(pair => KeyValuePair.Create(pair.Key, AsLines(pair.Value))));

                case JsonArray listed:
                    return new JsonArray(listed.Select(AsLines).ToArray());

                default:
                    return node?.DeepClone();
            }
        }
    }

    /// <summary>Reads a population from the text <see cref="Write(Population)"/> gives.</summary>
    /// <exception cref="ArgumentException">
    /// The text is no JSON, or is not what a population is written as. A field that leads to
    /// many with a filter, as such a field was written before it could be an expression, is
    /// told with what to write in its place.
    /// </exception>
    public static Population ReadPopulation(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        RefuseAFilteredField(text);
        return Read<Population>("a population", text);
    }

    /// <summary>
    /// Refuses a population one of whose fields that lead to many has a filter, with what to
    /// write in its place. Such a field was the other side of a relation field with a
    /// condition on the entities that lead back. It is now an expression that takes some of
    /// what a field without a condition leads to, so nothing is read from a filter: a
    /// definition that still states one is told, and is never taken for a field that leads
    /// to all of them.
    /// </summary>
    private static void RefuseAFilteredField(string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            // What is no JSON is told as that by the reader.
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object
                || !root.TryGetProperty("entityPopulationFields", out var fields)
                || fields.ValueKind is not JsonValueKind.Array)
            {
                return;
            }

            static string? Said(JsonElement of, string name) =>
                of.ValueKind is JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String
                    ? value.GetString()
                    : null;
            var population = Said(root, "pluralId") ?? Said(root, "singularId");
            foreach (var field in fields.EnumerateArray())
            {
                if (field.ValueKind is not JsonValueKind.Object || !field.TryGetProperty("filter", out var filter))
                {
                    continue;
                }

                // The condition as it is written, where it can be read, and the field that leads to all the entities
                // the filtered one leads to some of: the other side of the same relation field, with no condition.
                string? condition;
                try
                {
                    condition = ExpressionText.Write(ReadExpression(filter));
                }
                catch (ArgumentException)
                {
                    condition = null;
                }

                var (target, relation) = (Said(field, "target"), Said(field, "relation"));
                var all = fields.EnumerateArray()
                    .Where(other => other.ValueKind is JsonValueKind.Object
                        && !other.TryGetProperty("filter", out _)
                        && !other.TryGetProperty("expression", out _)
                        && Said(other, "target") == target
                        && Said(other, "relation") == relation)
                    .Select(other => Said(other, "id"))
                    .FirstOrDefault(id => id is not null);
                var taken = $".where({condition ?? "..."})";
                throw new ArgumentException(
                    $"Field '{Said(field, "id")}' of population '{population}' has a filter, which a field that leads to many no " +
                    "longer takes: it says which entities it leads to by an expression that takes some of what another field " +
                    "leads to. " +
                    (all is not null
                        ? $"In place of its relation and its filter, give it the expression {all}{taken}: field '{all}' leads to " +
                          $"all the entities that lead back by '{relation}'."
                        : $"Give the population a field that leads to all the entities of '{target}' that lead back by " +
                          $"'{relation}', with no filter, and give this one, in place of its relation and its filter, an expression " +
                          $"that takes some of those: the ID of that field, and then {taken}."));
            }
        }
    }

    /// <summary>Reads the mapping of a population from the text <see cref="Write(PopulationMapping)"/> gives.</summary>
    /// <exception cref="ArgumentException">The text is no JSON, or is not what such a mapping is written as.</exception>
    public static PopulationMapping ReadPopulationMapping(string text) => Read<PopulationMapping>("the mapping of a population", text);

    /// <summary>Reads a reference to a population from the text <see cref="Write(PopulationRef)"/> gives.</summary>
    /// <exception cref="ArgumentException">
    /// The text is no JSON, or is not what such a reference is written as: it does not name
    /// a population, or says something else.
    /// </exception>
    public static PopulationRef ReadPopulationRef(string text) => Read<PopulationRef>("a reference to a population", text);

    /// <summary>Reads an expression from JSON that holds its tree, or the line of text it is written as.</summary>
    /// <exception cref="ArgumentException">It is neither.</exception>
    internal static Expression ReadExpression(JsonElement element)
    {
        try
        {
            return element.Deserialize<Expression>(WithExpressionsAsText) ?? throw new ArgumentException("An expression is missing.");
        }
        catch (JsonException refusal)
        {
            throw new ArgumentException($"It is not what an expression is written as. {refusal.Message}");
        }
    }

    /// <summary>Writes an expression where a writer stands: as its tree, or as the line of text it is written as.</summary>
    internal static void WriteExpression(Utf8JsonWriter writer, Expression expression, bool asText) =>
        JsonSerializer.Serialize(writer, expression, asText ? WithExpressionsAsText : Options);

    private static T Read<T>(string what, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return JsonSerializer.Deserialize<T>(text, WithExpressionsAsText)
                ?? throw new ArgumentException($"The text is not {what}: it says nothing.");
        }
        catch (JsonException refusal)
        {
            throw new ArgumentException($"The text is not {what}. {refusal.Message}");
        }
    }

    /// <summary>An expression as a line of text where a tree would be.</summary>
    private sealed class ExpressionAsText : JsonConverter<Expression>
    {
        public override Expression? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType is JsonTokenType.String
                ? ExpressionText.Read(reader.GetString()!)
                : JsonSerializer.Deserialize<Expression>(ref reader, Options);

        public override void Write(Utf8JsonWriter writer, Expression value, JsonSerializerOptions options) =>
            writer.WriteStringValue(ExpressionText.Write(value));
    }

    /// <summary>
    /// A reference to a population, which names it by its plural ID. A text that names none,
    /// or says anything else, is not a reference, and is refused as it is read.
    /// </summary>
    private sealed class PopulationRefByItsId : JsonConverter<PopulationRef>
    {
        private const string Shape = "It is written as {\"population\": \"the plural ID of a population\"}.";

        public override PopulationRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType is not JsonTokenType.StartObject)
            {
                throw new JsonException($"A reference to a population is not written that way. {Shape}");
            }

            string? population = null;
            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                reader.Read();
                if (name is not "population")
                {
                    throw new JsonException($"A reference to a population says population, and not '{name}'. {Shape}");
                }

                if (reader.TokenType is not JsonTokenType.String || population is not null)
                {
                    throw new JsonException($"A reference to a population says {name} once, with an ID as text. {Shape}");
                }

                population = reader.GetString();
            }

            return population is null
                ? throw new JsonException($"A reference to a population names nothing. {Shape}")
                : new() { Population = population };
        }

        public override void Write(Utf8JsonWriter writer, PopulationRef value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            if (value.Population is { } population)
            {
                writer.WriteString("population", population);
            }

            writer.WriteEndObject();
        }
    }

    /// <summary>
    /// Keeps the text to what a definition states: what is worked out from that, such as the
    /// name to show, is not written, and a piece of an expression says which kind it is.
    /// </summary>
    private static void AsADefinitionSaysIt(JsonTypeInfo type)
    {
        if (type.Kind is JsonTypeInfoKind.Object)
        {
            foreach (var property in type.Properties.Where(property => property.Set is null).ToArray())
            {
                type.Properties.Remove(property);
            }
        }

        // A population that states no subset says nothing of subsets, so its text is what it was before there were any:
        // the list is written only where it holds one.
        if (type.Type == typeof(Population))
        {
            foreach (var property in type.Properties.Where(property => property.Name == "populationSubsetFields"))
            {
                property.ShouldSerialize = static (_, value) => value is IReadOnlyCollection<PopulationSubsetField> { Count: > 0 };
            }
        }

        // With expressions as text, a converter stands where the tree would be described.
        if (type.Type == typeof(Expression) && type.Kind is JsonTypeInfoKind.Object)
        {
            type.PolymorphismOptions = new JsonPolymorphismOptions
            {
                TypeDiscriminatorPropertyName = "piece",
                UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization,
                DerivedTypes =
                {
                    new JsonDerivedType(typeof(FieldExpression), "field"),
                    new JsonDerivedType(typeof(ValueExpression), "value"),
                    new JsonDerivedType(typeof(FunctionExpression), "function"),
                    new JsonDerivedType(typeof(MembersExpression), "members"),
                    new JsonDerivedType(typeof(OperationExpression), "operation"),
                },
            };
        }
    }
}
