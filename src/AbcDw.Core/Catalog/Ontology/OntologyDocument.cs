using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AbcDw;

/// <summary>
/// A definition of the ontology as a document: text that holds everything the definition
/// says, written the same way every time, and that reads back into the same definition.
/// </summary>
/// <remarks>
/// <para>
/// The document is JSON, with its properties always in the same order, each on a line of its
/// own, and its lines ending the same way on every machine. So two definitions that say the
/// same are the same text, whatever order their knowledge domains and tags were given in, and
/// two versions of one definition can be set against each other line by line.
/// </para>
/// <para>
/// It is what a revision holds of an object (<see cref="OntologyRevision"/>), and the form in
/// which a definition can be handed out of AbcDw and taken in again. It is not a second place
/// where definitions are kept: they are changed through <see cref="OntologyController"/> and
/// nowhere else.
/// </para>
/// <para>
/// What follows from a definition is not written: where a relation runs from and to is in its
/// ID, and which kind of rule a rule is follows from its subject.
/// </para>
/// </remarks>
public static class OntologyDocument
{
    private static readonly JsonWriterOptions Layout = new()
    {
        Indented = true,
        NewLine = "\n",

        // Text is written as it reads, so that a document can be read by a person. It is not put into a page as it is.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Writes a definition as a document, as it is registered.</summary>
    public static string Write(OntologyObjectDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var written = definition.AsRegistered();
        using var text = new MemoryStream();
        using (var json = new Utf8JsonWriter(text, Layout))
        {
            json.WriteStartObject();
            json.WriteString("kind", Word(written.Kind));
            json.WriteString("id", written.Id);
            json.WriteString("name", written.Name);
            switch (written)
            {
                case OntologyPopulationDefinition population:
                    json.WriteString("singularName", population.SingularName);
                    WriteList(json, "subsetOf", population.SubsetOf);
                    json.WriteString("membership", Word(population.Membership));
                    break;
                case OntologyRuleDefinition rule:
                    json.WriteString("subject", rule.Subject);
                    json.WriteString("statement", rule.Statement);
                    WriteList(json, "references", rule.References);
                    break;
            }

            WriteList(json, "domains", written.Domains);
            WriteList(json, "tags", written.Tags);
            json.WriteString("documentation", written.Documentation);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(text.ToArray());
    }

    /// <summary>
    /// How a document says what a rule is about, as <see cref="Write"/> writes it: for finding
    /// the documents of the rules about one object among many. Nothing else in a document
    /// reads like it, since a quotation mark inside a text is written with a backslash before it.
    /// </summary>
    internal static string SubjectAsWritten(string subject) => $"\"subject\": \"{subject}\"";

    /// <summary>Reads the definition a document holds.</summary>
    /// <exception cref="FormatException">
    /// The text is not a document of a definition, and the message says what is wrong with it.
    /// </exception>
    public static OntologyObjectDefinition Read(string document)
    {
        ArgumentNullException.ThrowIfNull(document);
        try
        {
            using var json = JsonDocument.Parse(document);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("The document of a definition is one JSON object.");
            }

            var kind = Text(root, "kind");
            var id = Text(root, "id");
            var name = Text(root, "name");
            var documentation = root.TryGetProperty("documentation", out var given) && given.ValueKind == JsonValueKind.String
                ? given.GetString()
                : null;
            var domains = List(root, "domains");
            var tags = List(root, "tags");
            return kind switch
            {
                "population" => new OntologyPopulationDefinition
                {
                    Id = id,
                    Name = name,
                    SingularName = Text(root, "singularName"),
                    Documentation = documentation,
                    Domains = domains,
                    Tags = tags,
                    SubsetOf = List(root, "subsetOf"),
                    Membership = root.TryGetProperty("membership", out var membership)
                        ? Parse<OntologyMembershipKind>(membership.GetString(), "membership")
                        : OntologyMembershipKind.Constrained,
                },
                "relation" => new OntologyRelationDefinition
                {
                    Id = id,
                    Name = name,
                    Documentation = documentation,
                    Domains = domains,
                    Tags = tags,
                },
                "rule" => new OntologyRuleDefinition
                {
                    Id = id,
                    Name = name,
                    Documentation = documentation,
                    Domains = domains,
                    Tags = tags,
                    Subject = Text(root, "subject"),
                    Statement = Text(root, "statement"),
                    References = List(root, "references"),
                },
                _ => throw new FormatException($"'{kind}' is not a kind of object of the ontology."),
            };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new FormatException($"The text is not the document of a definition: {error.Message}", error);
        }
    }

    /// <summary>How a kind is written in a document: its name in lower case, such as <c>population</c>.</summary>
    private static string Word<TKind>(TKind kind)
        where TKind : struct, Enum => kind.ToString().ToLowerInvariant();

    private static TKind Parse<TKind>(string? word, string property)
        where TKind : struct, Enum =>
        Enum.TryParse<TKind>(word, ignoreCase: true, out var kind) && Enum.IsDefined(kind)
            ? kind
            : throw new FormatException($"'{word}' is not something the {property} of a definition can be.");

    private static void WriteList(Utf8JsonWriter json, string property, IReadOnlyList<string> items)
    {
        json.WriteStartArray(property);
        foreach (var item in items)
        {
            json.WriteStringValue(item);
        }

        json.WriteEndArray();
    }

    private static string Text(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new FormatException($"The document of a definition says its {property} as text, and this one does not.");

    /// <summary>The texts of a list. A document that leaves the list out has none.</summary>
    private static string[] List(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var value))
        {
            return [];
        }

        return value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String)
            ? value.EnumerateArray().Select(item => item.GetString()!).ToArray()
            : throw new FormatException($"The document of a definition says its {property} as a list of texts, and this one does not.");
    }
}
