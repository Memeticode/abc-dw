namespace AbcDw;

/// <summary>
/// The tables that hold the ontology, in the <see cref="Schema"/> schema: every object, what
/// each kind of object says of others, the knowledge domains and what is filed under them,
/// the tags, every revision of each object, and the count of the changes. And how a row of
/// each is written and read.
/// </summary>
/// <remarks>
/// <para>
/// An object has one row in <see cref="Objects"/> for as long as its ID is its own, which is
/// for good: the row stays when the object is removed and says that it was. What a definition
/// says of other objects is in the tables beside it, with a table for each kind of object, so
/// that the database itself holds that a parent is a population and that a relation runs
/// between populations. Those rows are there for the objects that are there, and go when an
/// object is removed.
/// </para>
/// <para>
/// What a rule is about and what it refers to can be an object of more than one kind, so
/// those two refer to <see cref="Objects"/>, where the row of a removed object still is. That
/// nothing names an object that was removed is checked before a change is made, and the count
/// in <see cref="State"/> keeps what was checked true until the change is made.
/// </para>
/// <para>
/// A column that refers to an ID has the size of the longest ID, also where it only ever
/// holds a shorter one: a column and the column it refers to have one size on every engine.
/// </para>
/// <para>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to registering something.
/// </para>
/// </remarks>
internal static class OntologyRegistry
{
    public const string Schema = "ontology";

    public static readonly SqlObjectName Objects = new(Schema, "object");
    public static readonly SqlObjectName Populations = new(Schema, "population");
    public static readonly SqlObjectName PopulationParents = new(Schema, "population_parent");
    public static readonly SqlObjectName Relations = new(Schema, "relation");
    public static readonly SqlObjectName Rules = new(Schema, "rule");
    public static readonly SqlObjectName RuleReferences = new(Schema, "rule_reference");
    public static readonly SqlObjectName Domains = new(Schema, "domain");
    public static readonly SqlObjectName ObjectDomains = new(Schema, "object_domain");
    public static readonly SqlObjectName ObjectTags = new(Schema, "object_tag");
    public static readonly SqlObjectName Revisions = new(Schema, "object_revision");
    public static readonly SqlObjectName State = new(Schema, "state");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName Documentation = new("documentation");
    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName RemovedAt = new("removed_at");
    private static readonly SqlColumnName RemovedBy = new("removed_by");
    private static readonly SqlColumnName SingularName = new("singular_name");
    private static readonly SqlColumnName Membership = new("membership");
    private static readonly SqlColumnName PopulationId = new("population_id");
    private static readonly SqlColumnName ParentId = new("parent_id");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName SourceId = new("source_id");
    private static readonly SqlColumnName TargetId = new("target_id");
    private static readonly SqlColumnName SubjectId = new("subject_id");
    private static readonly SqlColumnName Statement = new("statement");
    private static readonly SqlColumnName RuleId = new("rule_id");
    private static readonly SqlColumnName ReferencedId = new("referenced_id");
    private static readonly SqlColumnName Description = new("description");
    private static readonly SqlColumnName ObjectId = new("object_id");
    private static readonly SqlColumnName DomainId = new("domain_id");
    private static readonly SqlColumnName Tag = new("tag");
    private static readonly SqlColumnName Definition = new("definition");
    private static readonly SqlColumnName ChangeNumber = new("change_number");
    private static readonly SqlColumnName Comment = new("comment");

    /// <summary>The one row of <see cref="State"/> has this in its key.</summary>
    private const int StateId = 1;

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // Every object that is or was: which kind it is, what it is called, its documentation,
        // and which revision it is at. One that was removed keeps its row, so that its ID is
        // not given to another.
        new SqlTable
        {
            Name = Objects,
            Columns =
            [
                AnId(Id),
                Text(Kind, 40),
                Text(Name, OntologyObjectDefinition.MaxNameLength),
                new SqlColumn { Name = Documentation, DataKind = SqlDataKind.String },
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = RemovedAt, DataKind = SqlDataKind.DateTimeOffset },
                Text(RemovedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },

        // What a population says beside that: what one of its members is called, and what its
        // parents and rules say of its members.
        new SqlTable
        {
            Name = Populations,
            Columns = [AnId(Id), Text(SingularName, OntologyObjectDefinition.MaxNameLength), Text(Membership, 40)],
            KeyColumns = [Id],
            ForeignKeys = [To("fk_population_object", Id, Objects)],
        },

        // The populations each population is a direct subset of, in the order they were written.
        new SqlTable
        {
            Name = PopulationParents,
            Columns =
            [
                AnId(PopulationId),
                AnId(ParentId),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
            ],
            KeyColumns = [PopulationId, ParentId],
            Indexes = [new SqlIndex { Name = "ix_population_parent_parent", KeyColumns = [new SqlSort(ParentId)] }],
            ForeignKeys =
            [
                To("fk_population_parent_population", PopulationId, Populations),
                To("fk_population_parent_parent", ParentId, Populations),
            ],
        },

        // The two populations each relation runs between. Its ID says them too, and they are
        // here so that the database holds that both are populations that are there.
        new SqlTable
        {
            Name = Relations,
            Columns = [AnId(Id), AnId(SourceId), AnId(TargetId)],
            KeyColumns = [Id],
            Indexes =
            [
                new SqlIndex { Name = "ix_relation_source", KeyColumns = [new SqlSort(SourceId)] },
                new SqlIndex { Name = "ix_relation_target", KeyColumns = [new SqlSort(TargetId)] },
            ],
            ForeignKeys =
            [
                To("fk_relation_object", Id, Objects),
                To("fk_relation_source", SourceId, Populations),
                To("fk_relation_target", TargetId, Populations),
            ],
        },

        // What each rule is about, and what it says must hold. This is the one place where it
        // is said which rules a population or a relation has.
        new SqlTable
        {
            Name = Rules,
            Columns = [AnId(Id), AnId(SubjectId), Text(Statement, OntologyRuleDefinition.MaxStatementLength)],
            KeyColumns = [Id],
            Indexes = [new SqlIndex { Name = "ix_rule_subject", KeyColumns = [new SqlSort(SubjectId)] }],
            ForeignKeys = [To("fk_rule_object", Id, Objects), To("fk_rule_subject", SubjectId, Objects)],
        },

        // The other objects each rule refers to, in the order they were written.
        new SqlTable
        {
            Name = RuleReferences,
            Columns =
            [
                AnId(RuleId),
                AnId(ReferencedId),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
            ],
            KeyColumns = [RuleId, ReferencedId],
            Indexes = [new SqlIndex { Name = "ix_rule_reference_referenced", KeyColumns = [new SqlSort(ReferencedId)] }],
            ForeignKeys =
            [
                To("fk_rule_reference_rule", RuleId, Rules),
                To("fk_rule_reference_referenced", ReferencedId, Objects),
            ],
        },

        // The knowledge domains.
        new SqlTable
        {
            Name = Domains,
            Columns =
            [
                Text(Id, OntologyId.MaxPlainLength),
                Text(Name, OntologyDomain.MaxNameLength),
                Text(Description, OntologyDomain.MaxDescriptionLength, isNullable: true),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },

        // Which object is filed under which knowledge domain.
        new SqlTable
        {
            Name = ObjectDomains,
            Columns = [AnId(ObjectId), Text(DomainId, OntologyId.MaxPlainLength)],
            KeyColumns = [ObjectId, DomainId],
            Indexes = [new SqlIndex { Name = "ix_object_domain_domain", KeyColumns = [new SqlSort(DomainId)] }],
            ForeignKeys = [To("fk_object_domain_object", ObjectId, Objects), To("fk_object_domain_domain", DomainId, Domains)],
        },

        // Which object has which tag. A tag is its own word, and is there while an object has it.
        new SqlTable
        {
            Name = ObjectTags,
            Columns = [AnId(ObjectId), Text(Tag, OntologyObjectDefinition.MaxTagLength)],
            KeyColumns = [ObjectId, Tag],
            Indexes = [new SqlIndex { Name = "ix_object_tag_tag", KeyColumns = [new SqlSort(Tag)] }],
            ForeignKeys = [To("fk_object_tag_object", ObjectId, Objects)],
        },

        // What was done to each object, an entry for each time, with the whole definition as
        // it was from then on, as a document. An entry is never changed.
        new SqlTable
        {
            Name = Revisions,
            Columns =
            [
                AnId(ObjectId),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Kind, 40),
                new SqlColumn { Name = Definition, DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = ChangeNumber, DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [ObjectId, Revision],
            ForeignKeys = [To("fk_object_revision_object", ObjectId, Objects)],
        },

        // One row: how many changes were made to the ontology. Every change moves it on by one.
        new SqlTable
        {
            Name = State,
            Columns =
            [
                new SqlColumn { Name = Id, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = ChangeNumber, DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>A column that holds the ID of an object, of whichever kind.</summary>
    private static SqlColumn AnId(SqlColumnName name) => Text(name, OntologyId.MaxLength);

    /// <summary>A foreign key from one column to the ID that is the key of another table.</summary>
    private static SqlForeignKey To(string name, SqlColumnName column, SqlObjectName table) => new()
    {
        Name = name,
        Columns = [column],
        ReferencedTable = table,
        ReferencedColumns = [Id],
    };

    // The count of the changes

    /// <summary>
    /// The command that counts one more change to the ontology, as the first command of the
    /// batch that makes the change. It fails, and the batch with it, when the count is no
    /// longer what it was when the change was checked.
    /// </summary>
    /// <param name="from">The count as it was read before the change was checked.</param>
    /// <param name="at">When the change is made.</param>
    /// <param name="context">Who makes it.</param>
    /// <remarks>
    /// A change is checked against the ontology as it is read, and made a moment later. This
    /// is what keeps the two together: of two changes that were checked against the same
    /// state, one moves the count on and the other finds that it has moved. Without it, two
    /// people could each make a population a subset of the other's and close a circle that
    /// neither check saw.
    /// </remarks>
    public static ISqlCommand Advance(long from, DateTimeOffset at, SqlContext? context) => from == 0
        ? new InsertRowsCommand(State, [Id, ChangeNumber, ChangedAt, ChangedBy], [[StateId, 1L, at, context?.User]])
        : new UpdateRowsCommand(
            State,
            [
                new SqlColumnValue(ChangeNumber, from + 1),
                new SqlColumnValue(ChangedAt, at),
                new SqlColumnValue(ChangedBy, context?.User),
            ])
        {
            Filters = [new SqlFilter(Id, SqlFilterOperator.Equal, StateId), new SqlFilter(ChangeNumber, SqlFilterOperator.Equal, from)],
            ExpectedRowCount = 1,
        };

    /// <summary>
    /// Whether a command is the one that counts a change, which is what fails when the ontology was
    /// changed meanwhile.
    /// </summary>
    public static bool IsAdvance(ISqlCommand command) => command switch
    {
        InsertRowsCommand insert => insert.Table == State,
        UpdateRowsCommand update => update.Table == State,
        _ => false,
    };

    /// <summary>The count a row of <see cref="State"/> holds.</summary>
    public static long ChangeNumberOf(RegistryRow row) => (long)row[ChangeNumber]!;

    // Writing objects

    /// <summary>
    /// The commands that record an object that is registered for the first time: the object,
    /// at revision 1, and what its definition says beside its name and documentation.
    /// </summary>
    /// <param name="definition">The definition as it is registered.</param>
    /// <param name="at">When it is registered.</param>
    /// <param name="context">Who registers it.</param>
    public static IEnumerable<ISqlCommand> Register(OntologyObjectDefinition definition, DateTimeOffset at, SqlContext? context)
    {
        yield return new InsertRowsCommand(
            Objects,
            [Id, Kind, Name, Documentation, Revision, CreatedAt, CreatedBy, ChangedAt, ChangedBy, RemovedAt, RemovedBy],
            [[
                definition.Id,
                definition.Kind.ToString(),
                definition.Name,
                definition.Documentation,
                1,
                at,
                context?.User,
                at,
                context?.User,
                null,
                null,
            ]]);
        foreach (var command in InsertParts(definition))
        {
            yield return command;
        }
    }

    /// <summary>
    /// The commands that record an object that is registered again after it was removed: its
    /// row says what it is now and no longer that it was removed, and what its definition
    /// says is recorded anew.
    /// </summary>
    /// <param name="definition">The definition as it is registered.</param>
    /// <param name="revision">The revision the object is at from then on, one more than it was at.</param>
    /// <param name="at">When it is registered again.</param>
    /// <param name="context">Who registers it.</param>
    public static IEnumerable<ISqlCommand> RegisterAgain(
        OntologyObjectDefinition definition, int revision, DateTimeOffset at, SqlContext? context)
    {
        yield return new UpdateRowsCommand(
            Objects,
            [
                new SqlColumnValue(Name, definition.Name),
                new SqlColumnValue(Documentation, definition.Documentation),
                new SqlColumnValue(Revision, revision),
                new SqlColumnValue(ChangedAt, at),
                new SqlColumnValue(ChangedBy, context?.User),
                new SqlColumnValue(RemovedAt, null),
                new SqlColumnValue(RemovedBy, null),
            ])
        {
            Filters = AtRevision(definition.Id, revision - 1),
            ExpectedRowCount = 1,
        };
        foreach (var command in InsertParts(definition))
        {
            yield return command;
        }
    }

    /// <summary>
    /// The commands that record a change to an object: what its row says, and whatever else
    /// its definition says differently from before. What stays the same is left alone.
    /// </summary>
    /// <param name="before">The definition as it is registered.</param>
    /// <param name="after">The definition as it is to be, of the same object.</param>
    /// <param name="revision">The revision the object is at from then on, one more than it was at.</param>
    /// <param name="at">When it is changed.</param>
    /// <param name="context">Who changes it.</param>
    public static IEnumerable<ISqlCommand> Change(
        OntologyObjectDefinition before, OntologyObjectDefinition after, int revision, DateTimeOffset at, SqlContext? context)
    {
        var id = after.Id;
        yield return new UpdateRowsCommand(
            Objects,
            [
                new SqlColumnValue(Name, after.Name),
                new SqlColumnValue(Documentation, after.Documentation),
                new SqlColumnValue(Revision, revision),
                new SqlColumnValue(ChangedAt, at),
                new SqlColumnValue(ChangedBy, context?.User),
            ])
        {
            Filters = AtRevision(id, revision - 1),
            ExpectedRowCount = 1,
        };

        switch (before, after)
        {
            case (OntologyPopulationDefinition was, OntologyPopulationDefinition population):
                var said = new List<SqlColumnValue>();
                if (was.SingularName != population.SingularName)
                {
                    said.Add(new SqlColumnValue(SingularName, population.SingularName));
                }

                if (was.Membership != population.Membership)
                {
                    said.Add(new SqlColumnValue(Membership, population.Membership.ToString()));
                }

                if (said.Count > 0)
                {
                    yield return new UpdateRowsCommand(Populations, said) { Filters = [Is(Id, id)], ExpectedRowCount = 1 };
                }

                if (!was.SubsetOf.SequenceEqual(population.SubsetOf))
                {
                    yield return new DeleteRowsCommand(PopulationParents) { Filters = [Is(PopulationId, id)] };
                    if (InsertParents(population) is { } parents)
                    {
                        yield return parents;
                    }
                }

                break;

            case (OntologyRuleDefinition was, OntologyRuleDefinition rule):
                if (was.Statement != rule.Statement)
                {
                    yield return new UpdateRowsCommand(Rules, [new SqlColumnValue(Statement, rule.Statement)])
                    {
                        Filters = [Is(Id, id)],
                        ExpectedRowCount = 1,
                    };
                }

                if (!was.References.SequenceEqual(rule.References))
                {
                    yield return new DeleteRowsCommand(RuleReferences) { Filters = [Is(RuleId, id)] };
                    if (InsertReferences(rule) is { } references)
                    {
                        yield return references;
                    }
                }

                break;
        }

        if (!before.Domains.SequenceEqual(after.Domains))
        {
            yield return new DeleteRowsCommand(ObjectDomains) { Filters = [Is(ObjectId, id)] };
            if (InsertDomains(after) is { } domains)
            {
                yield return domains;
            }
        }

        if (!before.Tags.SequenceEqual(after.Tags))
        {
            yield return new DeleteRowsCommand(ObjectTags) { Filters = [Is(ObjectId, id)] };
            if (InsertTags(after) is { } tags)
            {
                yield return tags;
            }
        }
    }

    /// <summary>
    /// The commands that record that an object was removed: what its definition said of other
    /// objects, of knowledge domains, and of tags goes, and its row stays and says that it
    /// was removed.
    /// </summary>
    /// <param name="definition">The definition as it is registered.</param>
    /// <param name="revision">The revision the object is at from then on, one more than it was at.</param>
    /// <param name="at">When it is removed.</param>
    /// <param name="context">Who removes it.</param>
    public static IEnumerable<ISqlCommand> Remove(OntologyObjectDefinition definition, int revision, DateTimeOffset at, SqlContext? context)
    {
        var id = definition.Id;
        if (definition.Tags.Count > 0)
        {
            yield return new DeleteRowsCommand(ObjectTags) { Filters = [Is(ObjectId, id)] };
        }

        if (definition.Domains.Count > 0)
        {
            yield return new DeleteRowsCommand(ObjectDomains) { Filters = [Is(ObjectId, id)] };
        }

        switch (definition)
        {
            case OntologyPopulationDefinition population:
                if (population.SubsetOf.Count > 0)
                {
                    yield return new DeleteRowsCommand(PopulationParents) { Filters = [Is(PopulationId, id)] };
                }

                yield return new DeleteRowsCommand(Populations) { Filters = [Is(Id, id)], ExpectedRowCount = 1 };
                break;

            case OntologyRelationDefinition:
                yield return new DeleteRowsCommand(Relations) { Filters = [Is(Id, id)], ExpectedRowCount = 1 };
                break;

            case OntologyRuleDefinition rule:
                if (rule.References.Count > 0)
                {
                    yield return new DeleteRowsCommand(RuleReferences) { Filters = [Is(RuleId, id)] };
                }

                yield return new DeleteRowsCommand(Rules) { Filters = [Is(Id, id)], ExpectedRowCount = 1 };
                break;
        }

        yield return new UpdateRowsCommand(
            Objects,
            [
                new SqlColumnValue(Revision, revision),
                new SqlColumnValue(ChangedAt, at),
                new SqlColumnValue(ChangedBy, context?.User),
                new SqlColumnValue(RemovedAt, at),
                new SqlColumnValue(RemovedBy, context?.User),
            ])
        {
            Filters = AtRevision(id, revision - 1),
            ExpectedRowCount = 1,
        };
    }

    /// <summary>
    /// The command that adds an entry to the record of what was done to an object. It fails
    /// when the object has an entry of that revision already.
    /// </summary>
    public static InsertRowsCommand Record(OntologyRevision revision) => new(
        Revisions,
        [ObjectId, Revision, Kind, Definition, ChangeNumber, ChangedAt, ChangedBy, Comment],
        [[
            revision.ObjectId,
            revision.Revision,
            revision.Kind.ToString(),
            OntologyDocument.Write(revision.Definition),
            revision.ChangeNumber,
            revision.ChangedAt,
            revision.ChangedBy,
            revision.Comment,
        ]]);

    /// <summary>
    /// The commands that record what a definition says beside its name and documentation: the row
    /// of its kind, its lists, its knowledge domains, and its tags.
    /// </summary>
    private static IEnumerable<ISqlCommand> InsertParts(OntologyObjectDefinition definition)
    {
        switch (definition)
        {
            case OntologyPopulationDefinition population:
                yield return new InsertRowsCommand(
                    Populations,
                    [Id, SingularName, Membership],
                    [[population.Id, population.SingularName, population.Membership.ToString()]]);
                if (InsertParents(population) is { } parents)
                {
                    yield return parents;
                }

                break;

            case OntologyRelationDefinition relation:
                yield return new InsertRowsCommand(
                    Relations, [Id, SourceId, TargetId], [[relation.Id, relation.Source, relation.Target]]);
                break;

            case OntologyRuleDefinition rule:
                yield return new InsertRowsCommand(Rules, [Id, SubjectId, Statement], [[rule.Id, rule.Subject, rule.Statement]]);
                if (InsertReferences(rule) is { } references)
                {
                    yield return references;
                }

                break;
        }

        if (InsertDomains(definition) is { } domains)
        {
            yield return domains;
        }

        if (InsertTags(definition) is { } tags)
        {
            yield return tags;
        }
    }

    private static InsertRowsCommand? InsertParents(OntologyPopulationDefinition population) => population.SubsetOf.Count == 0
        ? null
        : new InsertRowsCommand(
            PopulationParents,
            [PopulationId, ParentId, Position],
            population.SubsetOf.Select((parent, position) => (IReadOnlyList<object?>)[population.Id, parent, position]).ToArray());

    private static InsertRowsCommand? InsertReferences(OntologyRuleDefinition rule) => rule.References.Count == 0
        ? null
        : new InsertRowsCommand(
            RuleReferences,
            [RuleId, ReferencedId, Position],
            rule.References.Select((referenced, position) => (IReadOnlyList<object?>)[rule.Id, referenced, position]).ToArray());

    private static InsertRowsCommand? InsertDomains(OntologyObjectDefinition definition) => definition.Domains.Count == 0
        ? null
        : new InsertRowsCommand(
            ObjectDomains,
            [ObjectId, DomainId],
            definition.Domains.Select(domain => (IReadOnlyList<object?>)[definition.Id, domain]).ToArray());

    private static InsertRowsCommand? InsertTags(OntologyObjectDefinition definition) => definition.Tags.Count == 0
        ? null
        : new InsertRowsCommand(
            ObjectTags, [ObjectId, Tag], definition.Tags.Select(tag => (IReadOnlyList<object?>)[definition.Id, tag]).ToArray());

    // Writing knowledge domains

    /// <summary>The command that records a knowledge domain that is added.</summary>
    public static InsertRowsCommand Insert(OntologyDomain domain, DateTimeOffset at, SqlContext? context) => new(
        Domains,
        [Id, Name, Description, CreatedAt, CreatedBy, ChangedAt, ChangedBy],
        [[domain.Id, domain.Name, domain.Description, at, context?.User, at, context?.User]]);

    /// <summary>
    /// The command that records a change to what a knowledge domain is called and described as. It
    /// fails when the domain is not there.
    /// </summary>
    public static UpdateRowsCommand Change(OntologyDomain domain, DateTimeOffset at, SqlContext? context) => new(
        Domains,
        [
            new SqlColumnValue(Name, domain.Name),
            new SqlColumnValue(Description, domain.Description),
            new SqlColumnValue(ChangedAt, at),
            new SqlColumnValue(ChangedBy, context?.User),
        ])
    {
        Filters = [Is(Id, domain.Id)],
        ExpectedRowCount = 1,
    };

    /// <summary>
    /// The command that removes a knowledge domain. It fails when the domain is not there, and the
    /// database refuses it while an object is filed under it.
    /// </summary>
    public static DeleteRowsCommand DeleteDomain(string id) => new(Domains) { Filters = [Is(Id, id)], ExpectedRowCount = 1 };

    // Reading rows

    /// <summary>Checks that the database has the registry's tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name), context, cancellationToken);

    /// <summary>
    /// The filter that finds the row of one object, of one rule, of one relation, of one
    /// population, or of one knowledge domain, in the table of each.
    /// </summary>
    public static SqlFilter[] IdIs(string id) => [Is(Id, id)];

    /// <summary>
    /// The filter that finds what is recorded of one object in the tables of knowledge domains,
    /// tags, and revisions.
    /// </summary>
    public static SqlFilter[] OfObject(string id) => [Is(ObjectId, id)];

    /// <summary>The filter that finds one entry of the record of what was done to an object.</summary>
    public static SqlFilter[] RevisionIs(string id, int revision) =>
        [Is(ObjectId, id), new SqlFilter(Revision, SqlFilterOperator.Equal, revision)];

    /// <summary>
    /// The filter that finds the entries of the rules about one object: the ones whose document
    /// says so. It looks for the words whatever their capitals, so what it finds is read
    /// before it is taken for an entry of such a rule.
    /// </summary>
    public static SqlFilter[] OfRulesAbout(string subject) =>
        [new SqlFilter(Definition, SqlFilterOperator.Contains, OntologyDocument.SubjectAsWritten(subject))];

    /// <summary>The filter that finds the parents of one population.</summary>
    public static SqlFilter[] OfPopulation(string id) => [Is(PopulationId, id)];

    /// <summary>The filter that finds what one rule refers to.</summary>
    public static SqlFilter[] OfRule(string id) => [Is(RuleId, id)];

    /// <summary>The filter that finds what is filed under one knowledge domain.</summary>
    public static SqlFilter[] UnderDomain(string id) => [Is(DomainId, id)];

    /// <summary>The filter that finds the objects of one kind.</summary>
    public static SqlFilter[] OfKind(OntologyObjectKind kind) => [Is(Kind, kind.ToString())];

    /// <summary>The filter that leaves out the objects that were removed.</summary>
    public static SqlFilter[] NotRemoved { get; } = [new SqlFilter(RemovedAt, SqlFilterOperator.IsNull)];

    /// <summary>
    /// The filter that finds an object while it is at one revision, so that a change that was
    /// checked against that revision changes no other.
    /// </summary>
    private static SqlFilter[] AtRevision(string id, int revision) =>
        [Is(Id, id), new SqlFilter(Revision, SqlFilterOperator.Equal, revision)];

    /// <summary>The order objects, knowledge domains, and the rows of the kinds are read in: by ID.</summary>
    public static SqlSort[] ById { get; } = [new(Id)];

    /// <summary>The order the parents of populations are read in: population by population, each as they were written.</summary>
    public static SqlSort[] ParentOrder { get; } = [new(PopulationId), new(Position)];

    /// <summary>The order what rules refer to is read in: rule by rule, each as it was written.</summary>
    public static SqlSort[] ReferenceOrder { get; } = [new(RuleId), new(Position)];

    /// <summary>The order the entries of an object are listed in: the latest first.</summary>
    public static SqlSort[] LatestRevisionFirst { get; } = [new(Revision, Descending: true)];

    /// <summary>
    /// The order the entries of several objects are listed in: the latest change first. A
    /// change makes one entry, so no two entries have the same place.
    /// </summary>
    public static SqlSort[] LatestChangeFirst { get; } = [new(ChangeNumber, Descending: true)];

    /// <summary>
    /// The columns of the object table that tell what an object is, without its documentation: for
    /// reading many objects at once.
    /// </summary>
    public static SqlColumnName[] ListedColumns { get; } =
        [Id, Kind, Name, Revision, CreatedAt, CreatedBy, ChangedAt, ChangedBy, RemovedAt, RemovedBy];

    /// <summary>The one column that tells which rows a table keyed by an ID has, without what they hold.</summary>
    public static SqlColumnName[] IdColumns { get; } = [Id];

    /// <summary>The columns of the rule table that tell what each rule is about, without its statement.</summary>
    public static SqlColumnName[] SubjectColumns { get; } = [Id, SubjectId];

    /// <summary>The ID a row of the object table, of the table of a kind, or of the domain table is of.</summary>
    public static string IdOf(RegistryRow row) => row.Text(Id);

    /// <summary>The object a row of the tables of knowledge domains, tags, and revisions belongs to.</summary>
    public static string ObjectOf(RegistryRow row) => row.Text(ObjectId);

    /// <summary>Which kind of object a row of the object table is of.</summary>
    public static OntologyObjectKind KindOf(RegistryRow row) => Enum.Parse<OntologyObjectKind>(row.Text(Kind));

    /// <summary>What an object is called, as its row of the object table says.</summary>
    public static string NameOf(RegistryRow row) => row.Text(Name);

    /// <summary>The documentation of an object, as its row of the object table holds it.</summary>
    public static string? DocumentationOf(RegistryRow row) => (string?)row[Documentation];

    /// <summary>
    /// The revision an object is at, as its row of the object table says, or the revision a row of
    /// the revision table is.
    /// </summary>
    public static int RevisionOf(RegistryRow row) => (int)row[Revision]!;

    /// <summary>Whether a row of the object table is of an object that was removed.</summary>
    public static bool IsRemoved(RegistryRow row) => row[RemovedAt] is not null;

    /// <summary>What one member of a population is called, as its row of the population table says.</summary>
    public static string SingularNameOf(RegistryRow row) => row.Text(SingularName);

    /// <summary>What the parents and rules of a population say of its members, as its row of the population table says.</summary>
    public static OntologyMembershipKind MembershipOf(RegistryRow row) => Enum.Parse<OntologyMembershipKind>(row.Text(Membership));

    /// <summary>The population a row of the parent table belongs to.</summary>
    public static string PopulationOf(RegistryRow row) => row.Text(PopulationId);

    /// <summary>The parent a row of the parent table names.</summary>
    public static string ParentOf(RegistryRow row) => row.Text(ParentId);

    /// <summary>What a rule is about, as its row of the rule table says.</summary>
    public static string SubjectOf(RegistryRow row) => row.Text(SubjectId);

    /// <summary>What a rule says must hold, as its row of the rule table says.</summary>
    public static string StatementOf(RegistryRow row) => row.Text(Statement);

    /// <summary>The rule a row of the reference table belongs to.</summary>
    public static string RuleOf(RegistryRow row) => row.Text(RuleId);

    /// <summary>The object a row of the reference table names.</summary>
    public static string ReferencedOf(RegistryRow row) => row.Text(ReferencedId);

    /// <summary>The knowledge domain a row of the table of what is filed under them names.</summary>
    public static string DomainOf(RegistryRow row) => row.Text(DomainId);

    /// <summary>The tag a row of the tag table holds.</summary>
    public static string TagOf(RegistryRow row) => row.Text(Tag);

    /// <summary>The object a row of the object table records, with the definition it has.</summary>
    public static OntologyObjectState ToState(RegistryRow row, OntologyObjectDefinition definition) => new(
        definition,
        RevisionOf(row),
        (DateTimeOffset)row[CreatedAt]!,
        (string?)row[CreatedBy],
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (DateTimeOffset?)row[RemovedAt],
        (string?)row[RemovedBy]);

    /// <summary>
    /// The object a row of the object table records, as it is listed, with what it is filed under
    /// and its tags.
    /// </summary>
    public static OntologyObjectSummary ToSummary(RegistryRow row, IReadOnlyList<string> domains, IReadOnlyList<string> tags) => new(
        IdOf(row),
        KindOf(row),
        NameOf(row),
        RevisionOf(row),
        domains,
        tags,
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (DateTimeOffset?)row[RemovedAt]);

    /// <summary>The entry a row of the revision table records.</summary>
    public static OntologyRevision ToRevision(RegistryRow row) => new(
        ObjectOf(row),
        RevisionOf(row),
        Enum.Parse<OntologyRevisionKind>(row.Text(Kind)),
        OntologyDocument.Read(row.Text(Definition)),
        ChangeNumberOf(row),
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);

    /// <summary>The knowledge domain a row of the domain table records.</summary>
    public static OntologyDomainState ToDomain(RegistryRow row) => new(
        new OntologyDomain { Id = IdOf(row), Name = NameOf(row), Description = (string?)row[Description] },
        (DateTimeOffset)row[CreatedAt]!,
        (string?)row[CreatedBy],
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy]);

    private static SqlFilter Is(SqlColumnName column, string value) => new(column, SqlFilterOperator.Equal, value);
}
