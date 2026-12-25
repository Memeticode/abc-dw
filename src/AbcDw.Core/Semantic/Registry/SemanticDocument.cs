using System.Text.Encodings.Web;
using System.Text.Json;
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
/// description that is not given is left out, and an expression says which of its three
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
/// typed says <c>"condition": "equals(status, \"open\")"</c>, and what is saved is the tree.
/// </para>
/// <para>
/// What an entity says of its universal population is written as <c>universalPopulation</c>,
/// and is left out when it says nothing, so an entity that was written before there was such
/// a thing is written as it was. It is never written as null, and a text that says null there
/// is refused: left out and said to be nothing are two things to whoever saves an entity, and
/// null would be neither.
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
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false), new PopulationRefAsOneOfTwo() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AsADefinitionSaysIt } },
    };

    /// <summary>The same, with an expression read from its tree or from its line of text, and written as the line.</summary>
    private static readonly JsonSerializerOptions WithExpressionsAsText = new(Options) { Converters = { new ExpressionAsText() } };

    /// <summary>Writes a definition or a mapping as text.</summary>
    public static string Write(Entity entity) => JsonSerializer.Serialize(entity, Options);

    /// <inheritdoc cref="Write(Entity)"/>
    public static string Write(Population population) => JsonSerializer.Serialize(population, Options);

    /// <summary>
    /// Writes a population for a person to read: as <see cref="Write(Population)"/> does, but
    /// with each expression as the line of text <see cref="ExpressionText"/> gives. This is
    /// not what is saved.
    /// </summary>
    public static string WriteForReading(Population population) => JsonSerializer.Serialize(population, WithExpressionsAsText);

    /// <summary>
    /// Writes an entity for a person to read: as <see cref="Write(Entity)"/> does, but with
    /// each expression of its universal population as the line of text
    /// <see cref="ExpressionText"/> gives. This is not what is saved.
    /// </summary>
    public static string WriteForReading(Entity entity) => JsonSerializer.Serialize(entity, WithExpressionsAsText);

    /// <summary>
    /// Writes a reference to a population: <c>{"universalOf": "call"}</c> for the universal
    /// population of an entity, <c>{"population": "hot-leads"}</c> for a named one.
    /// </summary>
    public static string Write(PopulationRef reference) => JsonSerializer.Serialize(reference, Options);

    /// <inheritdoc cref="Write(Entity)"/>
    public static string Write(EntityMapping mapping) => JsonSerializer.Serialize(mapping, Options);

    /// <inheritdoc cref="Write(Entity)"/>
    public static string Write(PopulationAggregateDatasetMapping mapping) => JsonSerializer.Serialize(mapping, Options);

    /// <summary>Reads an entity from the text <see cref="Write(Entity)"/> gives.</summary>
    /// <exception cref="ArgumentException">The text is no JSON, or is not what an entity is written as.</exception>
    public static Entity ReadEntity(string text) => Read<Entity>("an entity", text);

    /// <summary>Reads a population from the text <see cref="Write(Population)"/> gives.</summary>
    /// <exception cref="ArgumentException">The text is no JSON, or is not what a population is written as.</exception>
    public static Population ReadPopulation(string text) => Read<Population>("a population", text);

    /// <summary>Reads the mapping of an entity from the text <see cref="Write(EntityMapping)"/> gives.</summary>
    /// <exception cref="ArgumentException">The text is no JSON, or is not what such a mapping is written as.</exception>
    public static EntityMapping ReadEntityMapping(string text) => Read<EntityMapping>("the mapping of an entity", text);

    /// <summary>Reads the mapping of a population from the text <see cref="Write(PopulationAggregateDatasetMapping)"/> gives.</summary>
    /// <exception cref="ArgumentException">The text is no JSON, or is not what such a mapping is written as.</exception>
    public static PopulationAggregateDatasetMapping ReadPopulationMapping(string text) =>
        Read<PopulationAggregateDatasetMapping>("the mapping of a population", text);

    /// <summary>Reads a reference to a population from the text <see cref="Write(PopulationRef)"/> gives.</summary>
    /// <exception cref="ArgumentException">
    /// The text is no JSON, or is not what such a reference is written as: it says neither of
    /// the two ways to name a population, or both, or something else.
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
    /// A reference to a population, which says exactly one of its two ways to name one. A text
    /// that says neither, both, or anything else is not a reference, and is refused as it is read.
    /// </summary>
    private sealed class PopulationRefAsOneOfTwo : JsonConverter<PopulationRef>
    {
        private const string Shape =
            "It is written as {\"universalOf\": \"the ID of an entity\"} or as {\"population\": \"the ID of a population\"}.";

        public override PopulationRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType is not JsonTokenType.StartObject)
            {
                throw new JsonException($"A reference to a population is not written that way. {Shape}");
            }

            string? universalOf = null;
            string? population = null;
            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                reader.Read();
                if (name is not ("universalOf" or "population"))
                {
                    throw new JsonException($"A reference to a population says universalOf or population, and not '{name}'. {Shape}");
                }

                if (reader.TokenType is not JsonTokenType.String || (name is "universalOf" ? universalOf : population) is not null)
                {
                    throw new JsonException($"A reference to a population says {name} once, with an ID as text. {Shape}");
                }

                if (name is "universalOf")
                {
                    universalOf = reader.GetString();
                }
                else
                {
                    population = reader.GetString();
                }
            }

            if (universalOf is null && population is null)
            {
                throw new JsonException($"A reference to a population names nothing. {Shape}");
            }

            if (universalOf is not null && population is not null)
            {
                throw new JsonException(
                    $"A reference to a population names both the universal population of entity '{universalOf}' and " +
                    $"population '{population}', and says one of the two. {Shape}");
            }

            return new() { UniversalOf = universalOf, Population = population };
        }

        public override void Write(Utf8JsonWriter writer, PopulationRef value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            if (value.UniversalOf is { } entity)
            {
                writer.WriteString("universalOf", entity);
            }

            if (value.Population is { } population)
            {
                writer.WriteString("population", population);
            }

            writer.WriteEndObject();
        }
    }

    /// <summary>
    /// Keeps the text to what a definition states: what is worked out from that, such as the
    /// name to show, is not written, a universal population that says nothing is left out,
    /// and a piece of an expression says which kind it is.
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

        if (type.Type == typeof(Entity))
        {
            var universal = type.Properties.First(property => property.PropertyType == typeof(UniversalPopulation));
            var set = universal.Set!;
            universal.ShouldSerialize = (_, said) => said is UniversalPopulation { IsEmpty: false };
            universal.Set = (entity, said) => set(
                entity,
                said ?? throw new JsonException(
                    $"It says {universal.Name} is null. Leave it out, or write it as {{}} for a universal population that says nothing."));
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
                },
            };
        }
    }
}
