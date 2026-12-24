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
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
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
