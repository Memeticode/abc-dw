// What a tool of the agent was given, as the chat shows it.

function read(input: string): Record<string, unknown> | null {
  try {
    const given: unknown = JSON.parse(input)
    return typeof given === 'object' && given !== null && !Array.isArray(given) ? (given as Record<string, unknown>) : null
  } catch {
    return null
  }
}

/** The SQL a tool was given, as it was written, line breaks and all. Null for a tool that was given none. */
export function sqlOf(input: string): string | null {
  const sql = read(input)?.sql
  return typeof sql === 'string' && sql.trim() !== '' ? sql : null
}

/**
 * What a tool was given, laid out to be read. SQL is shown as SQL, under the rest, with the
 * lines it was written in: inside JSON it would be one long line with its line breaks spelled out.
 */
export function laidOut(input: string): string {
  const given = read(input)
  if (given === null) return input
  const sql = sqlOf(input)
  if (sql === null) return JSON.stringify(given, null, 2)

  const { sql: _, ...rest } = given
  return Object.keys(rest).length === 0 ? sql : `${JSON.stringify(rest, null, 2)}\n\nsql:\n${sql}`
}

/** The ID a tool was given of what it is about, when it was given one. */
export function idOf(input: string): string | undefined {
  const id = read(input)?.id
  return typeof id === 'string' ? id : undefined
}
