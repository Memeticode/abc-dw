// The tags of incremental SQL: where a piece of SQL belongs that stands in the SQL of a
// transformation only when it is refreshed incrementally. The server decides what a tag is and
// what comes of it. This finds them as it does, so that the form can ask for the piece of each
// while the SQL is written.

/** Anything in braces that starts with the word, on one line: a tag, or what was meant to be one. */
const likeATag = /\{\s*incremental\b[^{}\r\n]*\}/gi

/** A tag as it is to be written, with its name when it has one. */
const aTag = /^\{incremental(?::([a-z0-9_]{1,40}))?\}$/

/** How a tag is written, for a message about one that is not. */
export const howATagIsWritten =
  'A tag is written {incremental}, or {incremental:name} with a name of up to 40 lower-case letters, digits, and underscores.'

/** The tag of a name, as it is written in the SQL. The tag without a name has the empty name. */
export const tagOf = (name: string | null) => (name === null || name === '' ? '{incremental}' : `{incremental:${name}}`)

/**
 * The names of the tags SQL holds, each once, in the order they first stand in it, with the empty
 * name for the tag without one. And what was meant to be a tag and is not written as one.
 */
export function tagsIn(sql: string): { names: string[]; unreadable: string[] } {
  const names: string[] = []
  const unreadable: string[] = []
  for (const found of sql.match(likeATag) ?? []) {
    const tag = aTag.exec(found)
    if (tag === null) unreadable.push(found)
    else if (!names.includes(tag[1] ?? '')) names.push(tag[1] ?? '')
  }
  return { names, unreadable }
}
