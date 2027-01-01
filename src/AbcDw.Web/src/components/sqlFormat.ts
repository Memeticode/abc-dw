// Laying SQL out: each clause on lines of its own, what belongs to it under it, keywords in capitals.

/** What laying SQL out came to: the SQL as it is laid out, or why it could not be. */
export type SqlLaidOut = { sql: string; why?: undefined } | { sql?: undefined; why: string }

/**
 * Lays SQL out over lines, in the SQL of the engine it is for, as the API names the engine. An
 * engine not known here gets standard SQL. Only how the SQL is spaced and the case of its
 * keywords change: what it says does not. A tag of incremental SQL, {incremental} or
 * {incremental:name}, and a tag that names an environment variable, {env:name}, are no SQL and
 * are left as they stand.
 *
 * What does the work is fetched when SQL is first laid out, so a page that never does carries
 * none of it.
 */
export async function layOutSql(sql: string, engine: string | undefined): Promise<SqlLaidOut> {
  const { formatDialect, postgresql, transactsql, sql: standard } = await import('sql-formatter')
  try {
    return {
      sql: formatDialect(sql, {
        dialect: engine === 'PostgreSQL' ? postgresql : engine === 'SQL Server' ? transactsql : standard,
        keywordCase: 'upper',
        tabWidth: 2,
        // Taken as a value that is filled in later, which is what it is.
        paramTypes: { custom: [{ regex: String.raw`\{(?:incremental(?::[a-z0-9_]+)?|env:[a-z][a-z0-9_]*)\}` }] },
      }),
    }
  } catch {
    // What it says of why is about its own reading of the SQL, in its own words, and helps nobody.
    return { why: 'This SQL could not be laid out, because it is not complete or not SQL the layout knows. It is left as it is.' }
  }
}
