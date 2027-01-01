using System.Data.Common;
using System.Diagnostics;

namespace AbcDw;

/// <summary>
/// Adds, changes, removes, and checks validations, reads what is registered of them and what
/// checking them found, says what the database makes of a SELECT statement that is to be a
/// validation, reads what fails one, and compares a registered validation with the
/// database.
/// </summary>
/// <remarks>
/// <para>
/// A validation is a record and one view, in the <c>validation</c> schema, whose statement
/// returns what fails it: rows of its subject's data, or, for an aggregate validation, what is
/// wrong with those rows taken together. Every change is one <see cref="BatchCommand"/>, so a
/// validation is never left half made. The <c>Plan</c> methods return that batch without
/// running it, for use with <see cref="PreviewBatchQuery"/>.
/// </para>
/// <para>
/// What is done to a validation is kept in the same batch, an entry for each time it is
/// added, changed, or removed, as <see cref="DataValidationChange"/> describes, with who did
/// it and why as the <see cref="SqlContext"/> given with the change says.
/// </para>
/// <para>
/// A check counts the rows the view returns and records what it found: the validation passed
/// when there are none, failed when there are some, and is broken when they could not be
/// counted. A check is made when it is asked for, and <see cref="DataRefreshController"/> has
/// every validation of a transformation checked once it has published that transformation's
/// rows. Adding or changing a validation does not check it.
/// </para>
/// <para>
/// What a check found holds until the validation's SQL is changed or its subject's rows are
/// published again. From then until it is checked again the validation counts as not
/// checked, which <see cref="DataValidationSummary"/> tells apart from passing.
/// </para>
/// <para>
/// A change, and a check that is asked for, shares the lock that a refresh run holds for
/// itself. So nothing about a validation changes under a run, and no check is asked for while
/// one runs: the run makes them.
/// </para>
/// </remarks>
public sealed class DataValidationController(ISqlDbController sql)
{
    /// <summary>
    /// How long the database is given to count the rows one validation returns. A
    /// validation that takes longer is recorded as broken, with that as the reason.
    /// </summary>
    public static TimeSpan CheckStatementTimeout { get; } = TimeSpan.FromMinutes(5);

    private DataTransformationController Transformations => new(sql);

    // Reading what is registered

    /// <summary>The validations of a subject, in the order of their numbers, each with the check that holds for it.</summary>
    /// <param name="subject">What the validations check the data of.</param>
    /// <param name="includeRemoved">True to list the validations that were removed as well.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">There is no such subject.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the validations do not exist.</exception>
    public async Task<IReadOnlyList<DataValidationState>> ListAsync(
        DataValidationSubject subject,
        bool includeRemoved = false,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        await RequireSubjectAsync(subject, context, cancellationToken);
        return await ReadStatesAsync(subject, includeRemoved, context, cancellationToken);
    }

    /// <summary>
    /// Reads one validation as it is registered, with the check that holds for it. One that
    /// was removed is returned too, and says that it was. Null when the subject never had a
    /// validation of that number.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no such subject.</exception>
    public async Task<DataValidationState?> GetAsync(
        DataValidationSubject subject, int number, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireSubjectAsync(subject, context, cancellationToken);
        return await ReadStateAsync(subject, number, context, cancellationToken);
    }

    /// <summary>
    /// How the validations of one subject stand, in numbers. A subject without validations,
    /// and one there is none of, has <see cref="DataValidationSummary.None"/>.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the validations do not exist.</exception>
    public async Task<DataValidationSummary> GetSummaryAsync(
        DataValidationSubject subject, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        subject.Check();
        var summaries = await ReadSummariesAsync(DataValidationRegistry.OfSubject(subject), context, cancellationToken);
        return summaries.GetValueOrDefault(subject, DataValidationSummary.None);
    }

    /// <summary>
    /// How the validations of every subject of one kind stand, by the ID of the subject. A
    /// subject without validations is not among them.
    /// </summary>
    /// <remarks>For a list of the subjects. The SQL of the validations is not read for it.</remarks>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the validations do not exist.</exception>
    public async Task<IReadOnlyDictionary<string, DataValidationSummary>> GetSummariesAsync(
        DataValidationSubjectKind kind, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        (await ReadSummariesAsync(DataValidationRegistry.OfKind(kind), context, cancellationToken))
        .ToDictionary(each => each.Key.Id, each => each.Value, StringComparer.Ordinal);

    /// <summary>
    /// Reads one page of the checks that were made of one validation, the newest first,
    /// whatever they found and whether or not what they found still holds.
    /// </summary>
    /// <param name="subject">What the validation checks the data of.</param>
    /// <param name="number">The validation's number.</param>
    /// <param name="limit">The most checks to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many checks to skip before the first one returned.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the validations do not exist.</exception>
    public async Task<DataRefreshPage<DataValidationCheck>> ListChecksAsync(
        DataValidationSubject subject,
        int number,
        int limit,
        int offset = 0,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        subject.Check();
        await DataValidationRegistry.RequireAsync(sql, context, cancellationToken);
        var page = await sql.QueryAsync(
            new GetRowsQuery(DataValidationRegistry.Checks, limit, offset)
            {
                Filters = DataValidationRegistry.ValidationIs(subject, number),
                Sorts = DataValidationRegistry.NewestCheckFirst,
            },
            context,
            cancellationToken);
        return new DataRefreshPage<DataValidationCheck>(
            page.Rows.Select(values => DataValidationRegistry.ToCheck(new RegistryRow(page.Columns, values))).ToArray(),
            page.TotalRowCount);
    }

    /// <summary>
    /// Reads what was done to one validation, the latest first: that it was added, each change
    /// to it, and that it was removed, each with who did it, when, and why, and with the
    /// validation as it was from then on.
    /// </summary>
    /// <param name="subject">What the validation checks the data of.</param>
    /// <param name="number">The validation's number. One that was removed has its changes still.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The entries. None when the subject never had a validation of that number.</returns>
    /// <exception cref="InvalidOperationException">There is no such subject.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the validations do not exist.</exception>
    /// <remarks>
    /// A validation that was added before changes were kept, and that was not changed since,
    /// has no entries. What is returned for it is what
    /// <see cref="DataValidationChange.Unrecorded"/> makes of the validation itself: one entry
    /// of the kind <see cref="DataValidationChangeKind.Existing"/>, and a second when it was
    /// removed.
    /// </remarks>
    public async Task<IReadOnlyList<DataValidationChange>> ListChangesAsync(
        DataValidationSubject subject, int number, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireSubjectAsync(subject, context, cancellationToken);
        var rows = await ReadAllAsync(
            DataValidationRegistry.Changes,
            DataValidationRegistry.ValidationIs(subject, number),
            DataValidationRegistry.LatestChangeFirst,
            context,
            cancellationToken);
        if (rows.Count > 0)
        {
            return rows.Select(DataValidationRegistry.ToChange).ToArray();
        }

        return await ReadStateAsync(subject, number, context, cancellationToken) is { } state
            ? DataValidationChange.Unrecorded(state).Reverse().ToArray()
            : [];
    }

    /// <summary>
    /// The checks that followed one execution of a refresh run, in the order of the numbers of
    /// their validations: what was found of each validation of a transformation when the
    /// execution had published its rows. Empty for an execution that published nothing.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the validations do not exist.</exception>
    public async Task<IReadOnlyList<DataValidationCheck>> ListChecksOfExecutionAsync(
        Guid executionId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataValidationRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await ReadAllAsync(
            DataValidationRegistry.Checks,
            DataValidationRegistry.OfExecution(executionId),
            DataValidationRegistry.ByNumber,
            context,
            cancellationToken);
        return rows.Select(DataValidationRegistry.ToCheck).ToArray();
    }

    // Looking at a SELECT statement before it is registered

    /// <summary>
    /// Asks the database what a SELECT statement returns and what it reads, without running
    /// it for its rows, and refuses a statement that cannot be a validation of the subject.
    /// </summary>
    /// <param name="subject">What the statement is to check the data of.</param>
    /// <param name="level">What a row the statement returns is to stand for.</param>
    /// <param name="validationSql">One SELECT statement in the database engine's own SQL.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">No SQL was given, or the level is not one there is.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no such subject, the statement is not one the input of a transformation could
    /// be, as <see cref="DataTransformationController.InspectAsync(string, SqlContext, CancellationToken)"/>
    /// tells, it does not read the subject's own data, or it is to be a validation of rows and
    /// does not return the columns that tell one row of that data from another. When the fault
    /// has a place in the statement, the exception is a <see cref="SqlStatementException"/>
    /// that tells it.
    /// </exception>
    /// <exception cref="NotSupportedException">A column's type has no data kind.</exception>
    /// <remarks>
    /// <para>
    /// A validation of a transformation reads that transformation's table. Beside the table it
    /// may read registered datasets, references, and the tables of other transformations.
    /// </para>
    /// <para>
    /// A validation of rows returns the table's merge key columns, under their names. What else it
    /// returns is up to whoever writes it: every column is shown with each row that fails. An
    /// aggregate validation returns what it likes, such as the number it found wanting and
    /// what it grouped by. Whether its statement aggregates is not looked at.
    /// </para>
    /// </remarks>
    public async Task<DataValidationInspection> InspectAsync(
        DataValidationSubject subject,
        DataValidationLevel level,
        string validationSql,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(validationSql))
        {
            throw new ArgumentException("There is no SQL to look at.");
        }

        if (!Enum.IsDefined(level))
        {
            throw new ArgumentException("The validation has a level that does not exist.");
        }

        var target = await RequireSubjectAsync(subject, context, cancellationToken);
        return await InspectAsync(target, level, validationSql, context, cancellationToken);
    }

    /// <summary>
    /// Runs a SELECT statement that could be a validation of the subject and returns the first
    /// rows it returns, which are what fails it now, with how many there are in all. Nothing
    /// is registered or kept.
    /// </summary>
    /// <param name="subject">What the statement is to check the data of.</param>
    /// <param name="level">What a row the statement returns is to stand for.</param>
    /// <param name="validationSql">One SELECT statement in the database engine's own SQL.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">
    /// The statement cannot be a validation of the subject, as <see cref="InspectAsync"/>
    /// tells, or the database refused to run it.
    /// </exception>
    /// <exception cref="TimeoutException">
    /// The statement ran longer than <see cref="DataTransformationController.PreviewStatementTimeout"/>.
    /// </exception>
    public async Task<SqlRowSet> PreviewRowsAsync(
        DataValidationSubject subject,
        DataValidationLevel level,
        string validationSql,
        int limit,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        await InspectAsync(subject, level, validationSql, context, cancellationToken);
        return await Transformations.ReadAsViewAsync(validationSql, limit, context, cancellationToken);
    }

    // Adding, changing, and removing

    /// <summary>
    /// Adds a validation to its subject: gives it the next number, records it, and creates its
    /// view, all of it or none. It is not checked: until it is, it counts as not checked.
    /// </summary>
    /// <returns>The validation as it was registered, with its number.</returns>
    /// <exception cref="ArgumentException">The definition breaks a rule that <see cref="DataValidation.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no such subject, its SQL cannot be a validation of the subject, as
    /// <see cref="InspectAsync"/> tells, the subject has as many validations as it can have,
    /// or something that is not a validation has the name its view would have.
    /// </exception>
    /// <exception cref="NotSupportedException">A column of the SQL has a type no data kind represents.</exception>
    /// <exception cref="SqlBatchException">The database refused a step, or a refresh is running.</exception>
    public async Task<DataValidation> AddAsync(
        DataValidation validation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var (registered, commands) = await PlanAddAsync(validation, context, cancellationToken);
        await sql.ExecuteAsync(commands, context, cancellationToken);
        return registered;
    }

    /// <summary>The validation as it would be registered, with the number it would get, and the commands that add it.</summary>
    /// <remarks>
    /// Every check that adding makes is made here, and nothing is created. So this is also how
    /// a definition is checked before it is added: it throws what <see cref="AddAsync"/> would
    /// throw, and the commands can be given to <see cref="PreviewBatchQuery"/> to see what the
    /// database makes of each step. The number and the revision of the definition that is
    /// given are not looked at.
    /// </remarks>
    public async Task<(DataValidation Validation, BatchCommand Commands)> PlanAddAsync(
        DataValidation validation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(validation);
        validation.Check();
        var subject = validation.Subject;
        var target = await RequireSubjectAsync(subject, context, cancellationToken);
        await InspectAsync(target, validation.Level, validation.Sql, context, cancellationToken);

        // The validations that were removed are counted for the number, and not for how many there are.
        var numbered = await RegistryRow.ReadAllAsync(
            sql,
            DataValidationRegistry.Validations,
            DataValidationRegistry.CountedColumns,
            DataValidationRegistry.OfSubject(subject),
            [],
            context,
            cancellationToken);
        if (numbered.Count(row => !DataValidationRegistry.IsRemoved(row)) >= DataValidation.MaxPerSubject)
        {
            throw new InvalidOperationException(
                $"No validation can be added to {subject.Label}: it has {DataValidation.MaxPerSubject}, which is the " +
                "most there can be. Remove one first.");
        }

        var number = numbered.Count == 0 ? 1 : numbered.Max(DataValidationRegistry.NumberOf) + 1;
        if (number > DataValidation.MaxNumber)
        {
            throw new InvalidOperationException(
                $"No validation can be added to {subject.Label}: every number up to {DataValidation.MaxNumber} has " +
                "been given, and a number is given once.");
        }

        var registered = new DataValidation
        {
            Subject = subject,
            Number = number,
            Level = validation.Level,
            Severity = validation.Severity,
            Name = validation.Name.Trim(),
            Description = Given(validation.Description),
            Sql = validation.Sql.Trim(),
            Revision = 1,
        };
        var view = DataValidationView.Of(
            registered, await Transformations.ValuesForAsync([registered.Sql], context, cancellationToken));
        if (await sql.QueryAsync(new GetRelationColumnsQuery(view.Name), context, cancellationToken) is not null)
        {
            throw new InvalidOperationException(
                $"Validation {number} cannot be added to {subject.Label} because {Label(view.Name)} already exists " +
                "and is not a validation.");
        }

        // Nothing is added while a refresh runs. The record comes first: its key is what
        // keeps two validations that are added at the same moment from getting one number.
        return (registered, new BatchCommand(
        [
            DataValidationRegistry.ShareRefreshLock(),
            .. DataValidationRegistry.Insert(registered, DateTimeOffset.UtcNow, context),
            .. await RemakeProceduresAsync(subject, validations => [.. validations, registered], context, cancellationToken),
            new CreateOrReplaceViewCommand(view),
        ]));
    }

    /// <summary>
    /// Changes a validation, all of it or none: its name, its description, its severity, and
    /// its SQL. Its view is made again from the SQL.
    /// </summary>
    /// <param name="validation">The definition as it is to be, under the subject and the number it is registered with.</param>
    /// <param name="context">Who is changing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The definition breaks a rule that <see cref="DataValidation.Check"/> checks.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is no such subject or no such validation, it was removed, its level is another
    /// one, or its SQL cannot be a validation of the subject, as <see cref="InspectAsync"/> tells.
    /// </exception>
    /// <exception cref="SqlBatchException">The database refused a step, or a refresh is running.</exception>
    /// <remarks>
    /// <para>
    /// A change to the SQL makes a new revision, and what checking the validation found no
    /// longer holds: it counts as not checked until it is checked again. A change to the rest
    /// alone leaves the revision and what was found as they are, also a change to the
    /// severity, which says how much what was found matters.
    /// </para>
    /// <para>
    /// Either kind of change is added to the record of the validation's changes, which
    /// <see cref="ListChangesAsync"/> reads, with who made it and why. A definition that is
    /// what the validation already is changes nothing and is not recorded: its view is made
    /// again, and that is all.
    /// </para>
    /// </remarks>
    public async Task ChangeAsync(
        DataValidation validation, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanChangeAsync(validation, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that change the validation.</summary>
    /// <remarks>Every check that changing makes is made here, and nothing is changed, as for <see cref="PlanAddAsync"/>.</remarks>
    public async Task<BatchCommand> PlanChangeAsync(
        DataValidation validation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(validation);
        validation.Check();
        var subject = validation.Subject;
        var target = await RequireSubjectAsync(subject, context, cancellationToken);
        var state = await RequireValidationAsync(subject, validation.Number, context, cancellationToken);
        var current = state.Validation;
        if (validation.Level != current.Level)
        {
            throw new InvalidOperationException(
                $"The level of {current.Label} cannot be changed. Remove the validation and add another.");
        }

        var isNewRevision = validation.Sql.Trim() != current.Sql;
        if (isNewRevision)
        {
            await InspectAsync(target, current.Level, validation.Sql, context, cancellationToken);
        }

        var changed = new DataValidation
        {
            Subject = subject,
            Number = current.Number,
            Level = current.Level,
            Severity = validation.Severity,
            Name = validation.Name.Trim(),
            Description = Given(validation.Description),
            Sql = validation.Sql.Trim(),
            Revision = current.Revision + (isNewRevision ? 1 : 0),
        };

        // Nothing is changed while a refresh runs. What is saved as it already is leaves the
        // record alone, so that when it was last changed stays true.
        var commands = new List<ISqlCommand> { DataValidationRegistry.ShareRefreshLock() };
        if (DataValidationChange.Differ(current, changed))
        {
            var now = DateTimeOffset.UtcNow;
            commands.Add(DataValidationRegistry.Change(changed, now, context));
            commands.AddRange(await RecordAsync(
                state, changed, DataValidationChangeKind.Changed, now, context, cancellationToken));
        }

        // The view is made again either way, so that one that was lost is there again once
        // its validation is saved.
        commands.AddRange(await RemakeProceduresAsync(
            subject,
            validations => validations.Select(each => each.Number == changed.Number ? changed : each).ToArray(),
            context,
            cancellationToken));
        commands.Add(new CreateOrReplaceViewCommand(DataValidationView.Of(
            changed, await Transformations.ValuesForAsync([changed.Sql], context, cancellationToken))));
        if (isNewRevision)
        {
            commands.Add(DataValidationRegistry.DeleteResult(subject, current.Number));
        }

        return new BatchCommand(commands);
    }

    /// <summary>
    /// Removes a validation: drops its view, and records that it was removed, by whom, and
    /// why. The record of it stays, with its changes and the checks that were made of it, and
    /// its number is not given to another.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no such subject or no such validation, or it was removed already.</exception>
    /// <exception cref="SqlBatchException">The database refused a step, or a refresh is running.</exception>
    public async Task RemoveAsync(
        DataValidationSubject subject, int number, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanRemoveAsync(subject, number, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that remove the validation.</summary>
    public async Task<BatchCommand> PlanRemoveAsync(
        DataValidationSubject subject, int number, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireSubjectAsync(subject, context, cancellationToken);
        var state = await RequireValidationAsync(subject, number, context, cancellationToken);
        var current = state.Validation;
        var now = DateTimeOffset.UtcNow;

        // Nothing is removed while a refresh runs.
        return new BatchCommand(
        [
            DataValidationRegistry.ShareRefreshLock(),
            new DropObjectCommand(DataValidationView.NameOf(current), SqlObjectKind.View),
            DataValidationRegistry.Remove(subject, number, now, context),
            .. await RecordAsync(state, current, DataValidationChangeKind.Removed, now, context, cancellationToken),
            DataValidationRegistry.DeleteResult(subject, number),
            .. await RemakeProceduresAsync(
                subject, validations => validations.Where(each => each.Number != number).ToArray(), context, cancellationToken),
        ]);
    }

    /// <summary>
    /// The commands that make the procedures that create and delete the table of the subject
    /// again, so that they create and drop the views of its validations as they are to be.
    /// </summary>
    /// <param name="subject">The transformation whose validations change.</param>
    /// <param name="after">Its validations as they are to be, from the ones it has, in order of their numbers.</param>
    /// <param name="context">Who is making the change and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    private async Task<IReadOnlyList<ISqlCommand>> RemakeProceduresAsync(
        DataValidationSubject subject,
        Func<IReadOnlyList<DataValidation>, IReadOnlyList<DataValidation>> after,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var transformation = await Transformations.GetAsync(subject.Id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{subject.Id}' is not registered.");
        var validations = after(await Transformations.ReadValidationsAsync(subject.Id, context, cancellationToken));
        return await Transformations.RemakeTableProceduresAsync(
            transformation, null, null, validations.OrderBy(each => each.Number).ToArray(), context, cancellationToken);
    }

    /// <summary>
    /// The commands that add what is done to a validation to the record of its changes, as
    /// its next entry.
    /// </summary>
    /// <param name="state">The validation as it is registered now.</param>
    /// <param name="after">The validation as it is from then on. For one that is removed, as it is now.</param>
    /// <param name="kind">What is done.</param>
    /// <param name="at">When it is done.</param>
    /// <param name="context">Who does it and why.</param>
    /// <param name="cancellationToken">Cancels the read of the entries there are.</param>
    /// <remarks>
    /// A validation that was added before changes were kept has no entries yet. It is given
    /// one first that says what it was until now, so that what this change did can be told.
    /// </remarks>
    private async Task<IReadOnlyList<ISqlCommand>> RecordAsync(
        DataValidationState state,
        DataValidation after,
        DataValidationChangeKind kind,
        DateTimeOffset at,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var validation = state.Validation;
        var recorded = await RegistryRow.ReadAllAsync(
            sql,
            DataValidationRegistry.Changes,
            DataValidationRegistry.SequenceColumns,
            DataValidationRegistry.ValidationIs(validation.Subject, validation.Number),
            [],
            context,
            cancellationToken);

        var commands = new List<ISqlCommand>();
        var last = recorded.Count == 0 ? 0 : recorded.Max(DataValidationRegistry.SequenceOf);
        if (last == 0)
        {
            var existing = DataValidationChange.Unrecorded(state)[0];
            commands.Add(DataValidationRegistry.Record(existing));
            last = existing.Sequence;
        }

        commands.Add(DataValidationRegistry.Record(DataValidationChange.Of(after, last + 1, kind, at, context)));
        return commands;
    }

    // Checking

    /// <summary>
    /// Checks one validation now: counts the rows its view returns, records what was found,
    /// and returns it.
    /// </summary>
    /// <param name="subject">What the validation checks the data of.</param>
    /// <param name="number">The validation's number.</param>
    /// <param name="context">Who asked for the check, which it records, or null when that is not known.</param>
    /// <param name="cancellationToken">Stops the check. Nothing is recorded then.</param>
    /// <exception cref="InvalidOperationException">
    /// There is no such subject or no such validation, it was removed, or a refresh is
    /// running, which checks the validations of what it publishes itself.
    /// </exception>
    /// <remarks>
    /// A validation that fails, and one that could not be checked, is an outcome that is
    /// recorded and returned, not an exception.
    /// </remarks>
    public async Task<DataValidationCheck> CheckAsync(
        DataValidationSubject subject, int number, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var target = await RequireSubjectAsync(subject, context, cancellationToken);
        var validation = (await RequireValidationAsync(subject, number, context, cancellationToken)).Validation;
        return await CheckAsync(validation, target, executionId: null, onRequest: true, context, cancellationToken);
    }

    /// <summary>
    /// Checks every validation of a subject now, one after another in the order of their
    /// numbers, and returns how they stand then.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no such subject, or a refresh is running.</exception>
    /// <remarks>
    /// Each check is recorded as it is made. When a refresh starts meanwhile, the checks that
    /// were made stay, and the refresh makes the rest for what it publishes.
    /// </remarks>
    public async Task<DataValidationSummary> CheckAllAsync(
        DataValidationSubject subject, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var target = await RequireSubjectAsync(subject, context, cancellationToken);
        foreach (var each in await ReadStatesAsync(subject, includeRemoved: false, context, cancellationToken))
        {
            await CheckAsync(each.Validation, target, executionId: null, onRequest: true, context, cancellationToken);
        }

        return DataValidationSummary.Of(await ReadStatesAsync(subject, includeRemoved: false, context, cancellationToken));
    }

    /// <summary>
    /// Checks every validation of a subject for the refresh run that has just published the
    /// subject's rows, and returns how they went.
    /// </summary>
    /// <param name="subject">What was published.</param>
    /// <param name="executionId">The execution that published it, which each check records.</param>
    /// <param name="context">Who asked for the refresh.</param>
    /// <param name="cancellationToken">Stops checking. What was checked until then stays recorded.</param>
    /// <exception cref="OperationCanceledException">Checking was stopped before every validation was checked.</exception>
    /// <remarks>
    /// The caller holds the lock of refresh runs, so nothing is shared here, and the
    /// validations are the same ones from the first check to the last.
    /// </remarks>
    internal async Task<DataValidationSummary> CheckAfterPublicationAsync(
        DataValidationSubject subject, Guid executionId, SqlContext? context, CancellationToken cancellationToken)
    {
        var target = await RequireSubjectAsync(subject, context, cancellationToken);
        var found = new List<(DataValidationSeverity Severity, DataValidationOutcome? Outcome)>();
        foreach (var each in await ReadStatesAsync(subject, includeRemoved: false, context, cancellationToken))
        {
            var check = await CheckAsync(each.Validation, target, executionId, onRequest: false, context, cancellationToken);
            found.Add((each.Validation.Severity, check.Outcome));
        }

        return DataValidationSummary.Of(found);
    }

    /// <summary>Makes one check and records it.</summary>
    /// <param name="validation">The validation as it is registered.</param>
    /// <param name="target">What its subject is in the database.</param>
    /// <param name="executionId">The execution of a refresh run the check follows, or null.</param>
    /// <param name="onRequest">
    /// True for a check that was asked for by itself, which shares the lock of refresh runs
    /// from before it counts until what it found is recorded.
    /// </param>
    /// <param name="context">Who asked.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    private async Task<DataValidationCheck> CheckAsync(
        DataValidation validation,
        Target target,
        Guid? executionId,
        bool onRequest,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        DataValidationCheck Found(DataValidationOutcome outcome, long? failingRows, string? reason)
        {
            var at = DateTimeOffset.UtcNow;
            return new DataValidationCheck(
                Guid.CreateVersion7(at),
                validation.Subject,
                validation.Number,
                validation.Revision,
                validation.Severity,
                outcome,
                failingRows,
                reason,
                at,
                context?.User,
                executionId,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        // One row is asked for, and with it comes how many there are in all. Of a row of the
        // subject's data, a column that tells it from the others is enough. What an aggregate
        // returns has no such column, so its first row is read as it is.
        // The view holds SQL a user wrote, so it is read as the engineer's role.
        var count = new GetRowsQuery(DataValidationView.NameOf(validation), 1)
        {
            Columns = validation.Level == DataValidationLevel.Row ? [target.MergeKeyColumns[0]] : [],
            RunAs = AbcDwRoles.UserSql,
        };
        string? reason;

        // Disposing the batch without committing it lets the share of the lock go.
        await using (var batch = await sql.BeginBatchAsync(context, CheckStatementTimeout, cancellationToken))
        {
            if (onRequest)
            {
                await batch.ExecuteAsync(DataValidationRegistry.ShareRefreshLock(), cancellationToken);
            }

            long? failing = null;
            try
            {
                failing = (await batch.QueryAsync(count, cancellationToken)).TotalRowCount;
                reason = null;
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                // Engines report a statement that was stopped in ways of their own.
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            catch (TimeoutException)
            {
                reason =
                    $"Counting the rows it returns took longer than the {CheckStatementTimeout.TotalMinutes:0} minutes a " +
                    "check is given.";
            }
            catch (Exception refused)
            {
                // Whatever stopped the count is why the validation could not be checked.
                reason = refused.Message;
            }

            if (failing is { } rows)
            {
                var check = Found(rows == 0 ? DataValidationOutcome.Passed : DataValidationOutcome.Failed, rows, null);
                foreach (var command in DataValidationRegistry.Record(check))
                {
                    await batch.ExecuteAsync(command, cancellationToken);
                }

                await batch.CommitAsync(cancellationToken);
                return check;
            }
        }

        // A count that fails undoes the batch it was made in, so what was found is recorded in one of its own.
        var broken = Found(DataValidationOutcome.Broken, null, reason);
        var record = new List<ISqlCommand>();
        if (onRequest)
        {
            record.Add(DataValidationRegistry.ShareRefreshLock());
        }

        record.AddRange(DataValidationRegistry.Record(broken));
        await sql.ExecuteAsync(new BatchCommand(record), context, cancellationToken);
        return broken;
    }

    // Reading what fails

    /// <summary>
    /// Reads a page of what fails a validation now: the rows its view returns at this moment,
    /// which need not be what its last check counted.
    /// </summary>
    /// <param name="subject">What the validation checks the data of.</param>
    /// <param name="number">The validation's number.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many rows to skip before the first one returned.</param>
    /// <param name="sorts">
    /// The order of the rows. When none is given, rows of the subject's data come in the order
    /// of its merge key, and what an aggregate validation returns in the order of its columns, the
    /// first column first.
    /// </param>
    /// <param name="filters">
    /// What a row has to meet to be among the rows, every one of them. With none, all rows
    /// are. The total the answer gives is of the rows that meet them.
    /// </param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">
    /// A column to sort or filter by is not one the validation returns, cannot be sorted by,
    /// or cannot be compared the way a filter asks, or a filter lacks the value it needs.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// There is no such subject or no such validation, it was removed, or its view is gone or
    /// can no longer be read.
    /// </exception>
    /// <exception cref="TimeoutException">The statement ran longer than a statement is given.</exception>
    public async Task<SqlRowSet> GetRowsAsync(
        DataValidationSubject subject,
        int number,
        int limit,
        int offset = 0,
        IReadOnlyList<SqlSort>? sorts = null,
        IReadOnlyList<SqlFilter>? filters = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var target = await RequireSubjectAsync(subject, context, cancellationToken);
        var validation = (await RequireValidationAsync(subject, number, context, cancellationToken)).Validation;
        var name = DataValidationView.NameOf(validation);
        var unreadable = validation.Level == DataValidationLevel.Row
            ? $"The rows that fail {validation.Label} could not be read."
            : $"What {validation.Label} returns could not be read.";

        // The columns are asked of the view as it is now, which a change to what it reads can have changed.
        SqlView? view;
        try
        {
            view = await sql.QueryAsync(new GetViewQuery(name), context, cancellationToken);
        }
        catch (NotSupportedException unusable)
        {
            throw new InvalidOperationException($"{unreadable} {unusable.Message}");
        }

        if (view is null)
        {
            throw new InvalidOperationException(
                $"{unreadable} Its view, {Label(name)}, is missing. Saving the validation again makes it again.");
        }

        SqlColumn Returned(SqlColumnName column) =>
            view.Columns.FirstOrDefault(each => each.Name == column)
            ?? throw new ArgumentException($"Validation {number} of {subject.Label} returns no column named '{column.Name}'.");
        foreach (var sort in sorts ?? [])
        {
            SqlRowRules.CheckSort(Returned(sort.Column));
        }

        foreach (var filter in filters ?? [])
        {
            SqlRowRules.CheckFilter(filter, Returned(filter.Column));
        }

        var query = new GetRowsQuery(name, limit, offset)
        {
            Columns = view.Columns.Select(column => column.Name).ToArray(),
            Filters = filters ?? [],
            Sorts = sorts is { Count: > 0 } ? sorts : DefaultOrder(validation, target, view),

            // The view holds SQL a user wrote, so it is read as the engineer's role.
            RunAs = AbcDwRoles.UserSql,
        };
        try
        {
            return await sql.QueryAsync(query, context, cancellationToken);
        }
        catch (Exception refused) when (refused is ArgumentException or DbException)
        {
            throw new InvalidOperationException($"{unreadable} {refused.Message}");
        }
    }

    // Comparing what is registered with the database

    /// <summary>
    /// Asks the database what the view of a registered validation returns and reads now: the
    /// columns of each row it returns, and what the view reads, in name order. Null when the
    /// view is not there, which it is not for a validation that was removed.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no such subject, or it never had a validation of that number.</exception>
    /// <exception cref="NotSupportedException">
    /// The view has a column whose type no data kind represents, or reads something the
    /// database cannot tell the place of.
    /// </exception>
    /// <remarks>
    /// What a validation returns and reads is not recorded when it is saved: it is what its
    /// view is in the database, which can have been changed outside AbcDw. What the view reads
    /// that a validation may not read is left out, and <see cref="GetProblemsAsync"/> says so.
    /// </remarks>
    public async Task<DataValidationInspection?> ReadViewAsync(
        DataValidationSubject subject, int number, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireSubjectAsync(subject, context, cancellationToken);
        var state = await ReadStateAsync(subject, number, context, cancellationToken)
            ?? throw new InvalidOperationException($"There is no validation {number} of {subject.Label}.");
        if (state.IsRemoved)
        {
            return null;
        }

        var name = DataValidationView.NameOf(state.Validation);
        if (await sql.QueryAsync(new GetViewQuery(name), context, cancellationToken) is not { } view)
        {
            return null;
        }

        var reads = await sql.QueryAsync(new GetViewDependenciesQuery(name), context, cancellationToken);
        return new DataValidationInspection(
            view.Columns, reads.Select(DataTransformationDependency.Of).OfType<DataTransformationDependency>().ToArray());
    }

    /// <summary>
    /// Compares a validation as it is registered with its view as it is in the database now,
    /// and says in words what no longer agrees. Empty when everything does, and for a
    /// validation that was removed. Nothing is changed.
    /// </summary>
    /// <remarks>
    /// What is looked at: that the view is there, that it can be read, that it still reads its
    /// subject's data and nothing a validation may not read, and, for a validation of rows,
    /// that it still returns the columns that tell one row of that data from another. Whether
    /// the view is the one the registered SQL defines is not looked at, and neither are its
    /// rows: a view that no longer works says so when the validation is checked.
    /// </remarks>
    /// <exception cref="InvalidOperationException">There is no such subject, or it never had a validation of that number.</exception>
    public async Task<IReadOnlyList<string>> GetProblemsAsync(
        DataValidationSubject subject, int number, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var target = await RequireSubjectAsync(subject, context, cancellationToken);
        var state = await ReadStateAsync(subject, number, context, cancellationToken)
            ?? throw new InvalidOperationException($"There is no validation {number} of {subject.Label}.");
        if (state.IsRemoved)
        {
            return [];
        }

        var name = DataValidationView.NameOf(state.Validation);
        SqlView? view;
        try
        {
            view = await sql.QueryAsync(new GetViewQuery(name), context, cancellationToken);
        }
        catch (NotSupportedException unusable)
        {
            return [$"Its view, {Label(name)}, has a column that cannot be used. {unusable.Message}"];
        }

        if (view is null)
        {
            return [$"Its view, {Label(name)}, is missing. Saving the validation again makes it again."];
        }

        var problems = new List<string>();
        try
        {
            var reads = await sql.QueryAsync(new GetViewDependenciesQuery(name), context, cancellationToken);
            if (!reads.Contains(target.Relation))
            {
                problems.Add($"Its view, {Label(name)}, no longer reads {Label(target.Relation)}.");
            }

            problems.AddRange(reads
                .Where(relation => DataTransformationDependency.Of(relation) is null)
                .Select(relation => $"Its view, {Label(name)}, now reads {Label(relation)}, which a validation cannot read."));
        }
        catch (NotSupportedException unfollowed)
        {
            problems.Add($"What its view, {Label(name)}, reads can no longer be told. {unfollowed.Message}");
        }

        var missing = state.Validation.Level == DataValidationLevel.Row
            ? target.MergeKeyColumns
                .Where(id => view.Columns.All(column => column.Name != id))
                .Select(id => id.Name)
                .ToArray()
            : [];
        if (missing.Length > 0)
        {
            problems.Add($"Its view, {Label(name)}, no longer returns {string.Join(", ", missing)}.");
        }

        return problems;
    }

    // Helpers

    /// <summary>What a subject is in the database, as far as validating it goes.</summary>
    /// <param name="Subject">The subject.</param>
    /// <param name="Relation">Where its data is: what each of its validations has to read.</param>
    /// <param name="MergeKeyColumns">The columns that tell one row of its data from another, which each of its validations of rows has to return.</param>
    private sealed record Target(DataValidationSubject Subject, SqlObjectName Relation, IReadOnlyList<SqlColumnName> MergeKeyColumns);

    /// <summary>
    /// Checks that the database has what validations need of it and that there is such a
    /// subject, and returns what the subject is in the database.
    /// </summary>
    /// <exception cref="ArgumentException">The subject is not written as one that can be validated.</exception>
    /// <exception cref="InvalidOperationException">There is no such subject.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the validations, or the schema of their views, do not exist.</exception>
    private async Task<Target> RequireSubjectAsync(
        DataValidationSubject subject, SqlContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        subject.Check();
        await DataValidationRegistry.RequireAsync(sql, context, cancellationToken);
        await AbcDwDatabase.RequireSchemaAsync(sql, DataValidationView.Schema, context, cancellationToken);

        // Transformations are the one kind there is, which the check above has made sure of.
        var transformation = await Transformations.GetAsync(subject.Id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{subject.Id}' is not registered.");
        return new Target(
            subject, DataTransformationInternalDefinition.OutputTableOf(transformation.Id), transformation.MergeKeyColumns);
    }

    /// <summary>Reads a validation that is there, to change, remove, check, or read the failing rows of.</summary>
    /// <exception cref="InvalidOperationException">The subject never had a validation of that number, or it was removed.</exception>
    private async Task<DataValidationState> RequireValidationAsync(
        DataValidationSubject subject, int number, SqlContext? context, CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(subject, number, context, cancellationToken)
            ?? throw new InvalidOperationException($"There is no validation {number} of {subject.Label}.");
        return state.IsRemoved
            ? throw new InvalidOperationException($"Validation {number} of {subject.Label} was removed.")
            : state;
    }

    /// <summary>
    /// What the database makes of a statement that is to be a validation of a subject at one
    /// level, with every rule of that level applied.
    /// </summary>
    private async Task<DataValidationInspection> InspectAsync(
        Target target,
        DataValidationLevel level,
        string validationSql,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var inspection = await Transformations.InspectAsync(validationSql, "validation", context, cancellationToken);
        var label = target.Subject.Label;
        if (inspection.Dependencies.All(dependency => dependency.Relation != target.Relation))
        {
            throw new InvalidOperationException(
                $"A validation of {label} must read its table, {Label(target.Relation)}: " +
                (level == DataValidationLevel.Row
                    ? "each row the validation returns stands for a row of that table that fails the check."
                    : "what the validation returns says what is wrong with the rows of that table."));
        }

        // What an aggregate returns are not rows of the table, so nothing has to tell them to be.
        if (level != DataValidationLevel.Row)
        {
            return new DataValidationInspection(inspection.Columns, inspection.Dependencies);
        }

        var missing = target.MergeKeyColumns
            .Where(id => inspection.Columns.All(column => column.Name != id))
            .Select(id => id.Name)
            .ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"A validation of {label} must return {(target.MergeKeyColumns.Count == 1 ? "its merge key column" : "its merge key columns")}, " +
                $"{string.Join(", ", target.MergeKeyColumns.Select(id => id.Name))}, so that each row that fails can be told " +
                $"from the others. The SQL does not return {string.Join(", ", missing)}.");
        }

        return new DataValidationInspection(inspection.Columns, inspection.Dependencies);
    }

    private async Task<IReadOnlyList<DataValidationState>> ReadStatesAsync(
        DataValidationSubject subject, bool includeRemoved, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await ReadAllAsync(
            DataValidationRegistry.Validations,
            includeRemoved
                ? DataValidationRegistry.OfSubject(subject)
                : [.. DataValidationRegistry.OfSubject(subject), .. DataValidationRegistry.NotRemoved],
            DataValidationRegistry.ByNumber,
            context,
            cancellationToken);
        var results = (await ReadAllAsync(
                DataValidationRegistry.Results, DataValidationRegistry.OfSubject(subject), [], context, cancellationToken))
            .ToDictionary(DataValidationRegistry.NumberOf);
        return rows
            .Select(row => DataValidationRegistry.ToState(row, results.GetValueOrDefault(DataValidationRegistry.NumberOf(row))))
            .ToArray();
    }

    private async Task<DataValidationState?> ReadStateAsync(
        DataValidationSubject subject, int number, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await ReadAllAsync(
            DataValidationRegistry.Validations,
            DataValidationRegistry.ValidationIs(subject, number),
            [],
            context,
            cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        var results = await ReadAllAsync(
            DataValidationRegistry.Results,
            DataValidationRegistry.ValidationIs(subject, number),
            [],
            context,
            cancellationToken);
        return DataValidationRegistry.ToState(rows[0], results.Count == 0 ? null : results[0]);
    }

    /// <summary>
    /// How the validations that some filters find stand, by subject. A check counts for a
    /// validation when it is of the revision the validation is at.
    /// </summary>
    private async Task<Dictionary<DataValidationSubject, DataValidationSummary>> ReadSummariesAsync(
        IReadOnlyList<SqlFilter> which, SqlContext? context, CancellationToken cancellationToken)
    {
        await DataValidationRegistry.RequireAsync(sql, context, cancellationToken);
        var results = (await ReadAllAsync(DataValidationRegistry.Results, which, [], context, cancellationToken))
            .ToDictionary(row => (DataValidationRegistry.SubjectOf(row), DataValidationRegistry.NumberOf(row)));
        var validations = await RegistryRow.ReadAllAsync(
            sql,
            DataValidationRegistry.Validations,
            DataValidationRegistry.CountedColumns,
            [.. which, .. DataValidationRegistry.NotRemoved],
            [],
            context,
            cancellationToken);
        return validations
            .GroupBy(DataValidationRegistry.SubjectOf)
            .ToDictionary(
                subject => subject.Key,
                subject => DataValidationSummary.Of(subject.Select(row => (
                    DataValidationRegistry.SeverityOf(row),
                    results.TryGetValue((subject.Key, DataValidationRegistry.NumberOf(row)), out var result)
                        && DataValidationRegistry.RevisionOf(result) == DataValidationRegistry.RevisionOf(row)
                        ? DataValidationRegistry.OutcomeOf(result)
                        : (DataValidationOutcome?)null))));
    }

    /// <summary>
    /// The order the rows of a validation's view are read in when none is asked for, so that a
    /// page of them is the same each time it is read.
    /// </summary>
    /// <remarks>
    /// Rows of the subject's data come in the order of its merge key, as far as the view returns it.
    /// What an aggregate returns has no ID, so it comes in the order of every column it can be
    /// sorted by, the first column first.
    /// </remarks>
    private static SqlSort[] DefaultOrder(DataValidation validation, Target target, SqlView view) =>
        validation.Level == DataValidationLevel.Row
            ? target.MergeKeyColumns
                .Where(id => view.Columns.Any(column => column.Name == id))
                .Select(id => new SqlSort(id))
                .ToArray()
            : view.Columns.Where(SqlRowRules.CanSort).Select(column => new SqlSort(column.Name)).ToArray();

    /// <summary>Text that says something, or null for text that is missing or only spaces.</summary>
    private static string? Given(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";

    private Task<List<RegistryRow>> ReadAllAsync(
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        RegistryRow.ReadAllAsync(sql, table, filters, sorts, context, cancellationToken);
}
