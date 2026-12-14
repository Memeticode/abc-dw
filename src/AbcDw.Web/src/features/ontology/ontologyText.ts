import type {
  OntologyMatch,
  OntologyMembership,
  OntologyObjectKind,
  OntologyRelated,
  OntologyRevisionKind,
  OntologyRuleKind,
} from '../../api/ontology'

// How the things of the ontology are put in words, and how its IDs and tags are written.

/** A kind of object in the middle of a sentence. */
export const kindWord: Record<OntologyObjectKind, string> = {
  Population: 'population',
  Relation: 'relation',
  Rule: 'rule',
}

/** Several objects of a kind, as a heading names them. */
export const kindHeading: Record<OntologyObjectKind, string> = {
  Population: 'Populations',
  Relation: 'Relations',
  Rule: 'Rules',
}

/** The kinds, in the order they are listed in. */
export const kinds: OntologyObjectKind[] = ['Population', 'Relation', 'Rule']

/** What each way of telling the members of a population says. */
export const membershipMeaning: Record<OntologyMembership, string> = {
  Constrained:
    'Every member is a member of each parent and meets each rule. Something that does all of that is not thereby a member: there is more to being one than is written here.',
  Exact: 'The members are exactly the things that are members of each parent and meet each rule.',
}

/** What a rule is, by what it is about. */
export const ruleKindLabel: Record<OntologyRuleKind, string> = {
  Membership: 'Membership rule',
  RelationConstraint: 'Relation constraint',
}

/** What an entry in the record of an object says was done. */
export const revisionKindLabel: Record<OntologyRevisionKind, string> = {
  Registered: 'Registered',
  Changed: 'Changed',
  Removed: 'Removed',
  RegisteredAgain: 'Registered again',
}

/** Where a search found its words, when that is not plain from the ID. */
export const matchLabel: Record<OntologyMatch, string | null> = {
  ExactId: null,
  Id: null,
  Name: 'In its name',
  SingularName: 'In its singular name',
  Statement: 'In its statement',
  Tag: 'In its tags',
  Domain: 'In its knowledge domains',
  Documentation: 'In its documentation',
}

/** The longest plain ID there can be, as the API has it. */
export const maxPlainIdLength = 72

/** The longest tag there can be. */
export const maxTagLength = 50

/**
 * Whether text is written as a plain ID: lower-case words of ASCII letters and digits, joined
 * by single hyphens, the first word starting with a letter. The API checks the same.
 */
export const isPlainId = (text: string) => text.length <= maxPlainIdLength && /^[a-z][a-z0-9]*(-[a-z0-9]+)*$/.test(text)

/** Whether text is written as a tag: lower-case words of ASCII letters and digits, joined by single hyphens. */
export const isTag = (text: string) => text.length <= maxTagLength && /^[a-z0-9]+(-[a-z0-9]+)*$/.test(text)

/**
 * The plain ID a name suggests: its words in lower case, joined by hyphens, without what an ID
 * cannot hold. `Sales Order` suggests `sales-order`. Empty when the name has no letter to
 * start an ID with. It is a suggestion in a field of a form: nothing is put right once it is sent.
 */
export function suggestId(name: string): string {
  return name
    .normalize('NFKD')
    .replace(/[\u0300-\u036f]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^[^a-z]+/, '')
    .slice(0, maxPlainIdLength)
    .replace(/-+$/, '')
}

/** The ID of the relation that says one thing of a population about another: the three, joined by two hyphens. */
export const relationIdOf = (source: string, predicate: string, target: string) => `${source}--${predicate}--${target}`

/**
 * Looks up the objects an answer names by their IDs. An ID the answer does not tell is
 * answered as an object nothing is known of, called by its ID.
 */
export function relatedBy(related: readonly OntologyRelated[]): (id: string) => OntologyRelated {
  const known = new Map(related.map((each) => [each.id, each]))
  return (id) => known.get(id) ?? { id, kind: null, name: id, statement: null, isRemoved: false }
}
