// What changed between two pieces of SQL, as the parts that went, came, and stayed.

/** A run of text of the SQL, and whether it is in both, only in the earlier, or only in the later. */
export interface DiffPart {
  kind: 'same' | 'removed' | 'added'
  text: string
}

/** Above this many pairs of pieces, words are too many to compare, and whole lines are compared. */
const mostPairs = 4_000_000

/** The words of the SQL with the blanks between them as pieces of their own, so that put together they are the SQL. */
const words = (sql: string) => sql.split(/(\s+)/).filter((piece) => piece !== '')

/** The lines of the SQL, each with its line break. */
const lines = (sql: string) => sql.split(/(?<=\n)/).filter((piece) => piece !== '')

/**
 * Compares two pieces of SQL word by word and answers with the later one, in order, with what
 * the earlier one had in its place put before each change. Blanks count: SQL that was only
 * laid out differently shows as changed where the layout is.
 */
export function diffSql(before: string, after: string): DiffPart[] {
  let a = words(before)
  let b = words(after)
  if (a.length * b.length > mostPairs) {
    a = lines(before)
    b = lines(after)
  }

  // The longest run of pieces both have in the same order, found from the ends backwards.
  const width = b.length + 1
  const longest = new Uint32Array((a.length + 1) * width)
  for (let i = a.length - 1; i >= 0; i--) {
    for (let j = b.length - 1; j >= 0; j--) {
      longest[i * width + j] =
        a[i] === b[j] ? longest[(i + 1) * width + j + 1] + 1 : Math.max(longest[(i + 1) * width + j], longest[i * width + j + 1])
    }
  }

  const parts: DiffPart[] = []
  const add = (kind: DiffPart['kind'], text: string) => {
    const last = parts[parts.length - 1]
    if (last?.kind === kind) last.text += text
    else parts.push({ kind, text })
  }
  let i = 0
  let j = 0
  while (i < a.length && j < b.length) {
    if (a[i] === b[j]) {
      add('same', a[i])
      i++
      j++
    } else if (longest[(i + 1) * width + j] >= longest[i * width + j + 1]) {
      add('removed', a[i++])
    } else {
      add('added', b[j++])
    }
  }
  while (i < a.length) add('removed', a[i++])
  while (j < b.length) add('added', b[j++])
  return parts
}
