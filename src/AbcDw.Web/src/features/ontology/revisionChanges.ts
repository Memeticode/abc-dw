import type { OntologyDefinition } from '../../api/ontology'

// What one entry in the record of an object says differently from the entry before it.

/** A part of a definition that can say something else from one entry to the next. */
export type DefinitionPart =
  | 'name'
  | 'singularName'
  | 'subsetOf'
  | 'membership'
  | 'subject'
  | 'statement'
  | 'references'
  | 'domains'
  | 'tags'
  | 'documentation'

/** The parts, in the order they are listed in. */
const parts: DefinitionPart[] = [
  'name',
  'singularName',
  'subsetOf',
  'membership',
  'subject',
  'statement',
  'references',
  'domains',
  'tags',
  'documentation',
]

/** How each part is named in a sentence that says what was changed. */
export const partSaid: Record<DefinitionPart, string> = {
  name: 'the name',
  singularName: 'the singular name',
  subsetOf: 'what it is a subset of',
  membership: 'the membership',
  subject: 'what it is about',
  statement: 'the statement',
  references: 'what it refers to',
  domains: 'the knowledge domains',
  tags: 'the tags',
  documentation: 'the documentation',
}

const same = (one: unknown, other: unknown) => JSON.stringify(one ?? null) === JSON.stringify(other ?? null)

/**
 * The parts of a definition that say something else than they did in the entry before, in the
 * order they are listed in. A list that names the same things in another order is among them:
 * the order is part of what was written.
 */
export function changedParts(before: OntologyDefinition, after: OntologyDefinition): DefinitionPart[] {
  return parts.filter((part) => !same(before[part], after[part]))
}
