import { api } from './client'
import type { Preview } from './preview'

// The ontology endpoints of the API, with the shapes they take and return.

/** The kinds of object the ontology has. */
export type OntologyObjectKind = 'Population' | 'Relation' | 'Rule'

/**
 * How the members of a population are told. Constrained: a member meets its parents and its
 * rules, and not everything that meets them is a member. Exact: everything that meets them is.
 */
export type OntologyMembership = 'Constrained' | 'Exact'

/** What a rule is about: who is a member of a population, or what must hold for a relation. */
export type OntologyRuleKind = 'Membership' | 'RelationConstraint'

/** What an entry in the record of an object says was done. */
export type OntologyRevisionKind = 'Registered' | 'Changed' | 'Removed' | 'RegisteredAgain'

/** What a definition says of another object. */
export type OntologyEdgeKind = 'Subset' | 'Relation' | 'RuleSubject' | 'RuleReference'

/** Where the words of a search were found, from the plainest to the least plain. */
export type OntologyMatch = 'ExactId' | 'Id' | 'Name' | 'SingularName' | 'Statement' | 'Tag' | 'Domain' | 'Documentation'

/** What the definition of an object says. What its kind does not say is null. */
export interface OntologyDefinition {
  id: string
  kind: OntologyObjectKind
  /** What it is called. A population is called in the plural, as the collection it is: Sales Orders. */
  name: string
  /** What it means, in Markdown, or null when nothing was written. */
  documentation: string | null
  /** The IDs of the knowledge domains it is filed under. */
  domains: string[]
  tags: string[]
  /** For a population, what one of its members is called: Sales Order. */
  singularName: string | null
  /** For a population, the populations it is a direct subset of, in the order they were written. */
  subsetOf: string[] | null
  membership: OntologyMembership | null
  /** For a relation, the population it runs from, what it says of it, and the population it runs to. Its ID says all three. */
  source: string | null
  predicate: string | null
  target: string | null
  /** For a rule, the population or the relation it is about. */
  subject: string | null
  ruleKind: OntologyRuleKind | null
  /** For a rule, what must hold. */
  statement: string | null
  /** For a rule, the other objects it speaks of, in the order they were written. */
  references: string[] | null
}

/** An object that an answer names: enough of it to show it and to lead to it. */
export interface OntologyRelated {
  id: string
  /** Null when no object ever had the ID. */
  kind: OntologyObjectKind | null
  /** What it is called. Its ID when it is not known. */
  name: string
  /** For a rule that is there, what must hold. */
  statement: string | null
  /** True when it was removed, which an old revision can still name. */
  isRemoved: boolean
}

/** What other objects say of an object, and what follows from what it says. Each is a list of IDs. */
export interface OntologyLinks {
  /** For a population, the populations that are direct subsets of it. */
  children: string[]
  /** For a population, everything it is a subset of, directly or through others, the nearest first. */
  ancestors: string[]
  /** For a population, everything that is a subset of it, the nearest first. */
  descendants: string[]
  outgoingRelations: string[]
  incomingRelations: string[]
  /** The rules about it. */
  rules: string[]
  /** The rules that refer to it. */
  referrers: string[]
}

/** An object as it is registered, with what the graph tells of it. */
export interface OntologyObject {
  /** What its definition says now. For an object that was removed, what it said when it went. */
  definition: OntologyDefinition
  revision: number
  createdAt: string
  createdBy: string | null
  changedAt: string
  changedBy: string | null
  /** When it was removed, or null for an object that is there. */
  removedAt: string | null
  removedBy: string | null
  /** Null for an object that was removed, of which nothing says anything. */
  links: OntologyLinks | null
  /** What is worth a second look about it, in words. */
  notes: string[]
  /** Every other object the answer names, each once. */
  related: OntologyRelated[]
}

/** An object as it is listed or found. */
export interface OntologyListItem {
  id: string
  kind: OntologyObjectKind
  name: string
  revision: number
  domains: string[]
  tags: string[]
  changedAt: string
  changedBy: string | null
  removedAt: string | null
  /** For a population that is there, what one of its members is called. */
  singularName: string | null
  source: string | null
  predicate: string | null
  target: string | null
  subject: string | null
  ruleKind: OntologyRuleKind | null
  statement: string | null
  /** Where the words of a search were found. Null when no words were asked for. */
  match: OntologyMatch | null
  /** For words found in the statement or the documentation, the text around the first of them. */
  excerpt: string | null
}

export interface OntologyList {
  /** The plainest finds first, and in order of their IDs otherwise. */
  items: OntologyListItem[]
  totalCount: number
}

/** One entry in the record of what was done to an object, with the whole definition as it was from then on. */
export interface OntologyRevision {
  /** Which entry of the object it is: 1 for its first. */
  revision: number
  kind: OntologyRevisionKind
  /** What the definition said from then on. For a removal, what it said when it went. */
  definition: OntologyDefinition
  /** The same definition as text that is written the same way every time. */
  document: string
  /** Which change to the ontology made the entry, counted over all objects. */
  changeNumber: number
  changedAt: string
  changedBy: string | null
  comment: string | null
}

export interface OntologyRevisions {
  /** The latest first. */
  revisions: OntologyRevision[]
  /** Every other object an entry names, each once, as it is called now. */
  related: OntologyRelated[]
}

/** Something another definition says of an object, which stands in the way of removing it. */
export interface OntologyDependent {
  kind: OntologyEdgeKind
  from: string
  to: string
  /** The object whose definition says it, which is the one to remove or change first. */
  definedBy: string
  /** The same in words. */
  says: string
}

export interface OntologyDependents {
  dependents: OntologyDependent[]
  related: OntologyRelated[]
}

/** One thing a definition says of another object. */
export interface OntologyEdge {
  kind: OntologyEdgeKind
  /** Where it starts: the subset, the population the relation runs from, or the rule. */
  from: string
  /** Where it ends: the parent, the population the relation runs to, what the rule is about, or what it refers to. */
  to: string
  /** The object whose definition says it. For a relation that is the relation, which is neither end. */
  definedBy: string
}

/** A part of the graph of the ontology, or all of it. */
export interface OntologyGraph {
  /** The object the part is around, or null for the whole graph. */
  focus: string | null
  nodes: OntologyRelated[]
  edges: OntologyEdge[]
}

/** What the ontology holds, in numbers. */
export interface OntologyOverview {
  changeNumber: number
  populations: number
  relations: number
  rules: number
  domains: number
  tags: number
}

/** A knowledge domain, and how much is filed under it. */
export interface OntologyDomain {
  id: string
  name: string
  description: string | null
  createdAt: string
  createdBy: string | null
  changedAt: string
  changedBy: string | null
  /** How many objects are filed under it. It can be removed when that is none. */
  objects: number
}

/** A knowledge domain to add, or what one that is there is to be called. */
export interface OntologyDomainDraft {
  id: string
  name: string
  description: string | null
}

export interface OntologyTag {
  tag: string
  objects: number
}

/**
 * An object to register, or what one that is there is to become. It says what its kind of
 * object can say and nothing else: the API refuses the rest.
 */
export interface OntologyDraft {
  kind: OntologyObjectKind
  id: string
  name: string
  documentation: string | null
  domains: string[]
  tags: string[]
  /** For a population, what one of its members is called. A population has to say it. */
  singularName?: string
  subsetOf?: string[]
  membership?: OntologyMembership
  subject?: string
  statement?: string
  references?: string[]
  /** For a change, the revision it was made from. The change is refused when the object is at another by now. */
  fromRevision?: number
  /** Why it is registered or changed. It is kept with the revision, and is no part of the object. */
  comment: string | null
}

/** Which objects to list or find. */
export interface OntologyQuery {
  search?: string
  kind?: OntologyObjectKind
  domain?: string
  tag?: string
  /** True for the objects that were removed as well. */
  removed?: boolean
}

function queryText(parts: Record<string, string | number | boolean | null | undefined>): string {
  const query = new URLSearchParams()
  for (const [name, value] of Object.entries(parts)) {
    if (value !== undefined && value !== null && value !== '' && value !== false) query.set(name, String(value))
  }
  const text = query.toString()
  return text === '' ? '' : `?${text}`
}

const objectPath = (id: string) => `/ontology/objects/${encodeURIComponent(id)}`
const domainPath = (id: string) => `/ontology/domains/${encodeURIComponent(id)}`

export const getOverview = () => api.get<OntologyOverview>('/ontology')

/** The objects, or the ones a search finds. */
export const listObjects = (query: OntologyQuery = {}) =>
  api.get<OntologyList>(
    `/ontology/objects${queryText({
      search: query.search?.trim(),
      kind: query.kind,
      domain: query.domain,
      tag: query.tag,
      removed: query.removed,
    })}`,
  )

export const getObject = (id: string) => api.get<OntologyObject>(objectPath(id))
export const registerObject = (draft: OntologyDraft) => api.post<OntologyObject>('/ontology/objects', draft)
export const previewRegisterObject = (draft: OntologyDraft) => api.post<Preview>('/ontology/objects?preview=true', draft)
export const changeObject = (draft: OntologyDraft) => api.put<OntologyObject>(objectPath(draft.id), draft)
export const previewChangeObject = (draft: OntologyDraft) => api.put<Preview>(`${objectPath(draft.id)}?preview=true`, draft)

/** Removes an object that no other definition names. The revision is the one that was looked at. */
export const removeObject = (id: string, fromRevision: number, comment: string | null) =>
  api.delete<void>(`${objectPath(id)}${queryText({ fromRevision, comment })}`)
export const previewRemoveObject = (id: string, fromRevision: number, comment: string | null) =>
  api.delete<Preview>(`${objectPath(id)}${queryText({ preview: true, fromRevision, comment })}`)

/** What was done to an object, the latest first. */
export const listRevisions = (id: string) => api.get<OntologyRevisions>(`${objectPath(id)}/revisions`)

/** What was done to the rules about an object, the latest first, also to the rules that were removed since. */
export const listRuleRevisions = (id: string) => api.get<OntologyRevisions>(`${objectPath(id)}/rule-revisions`)

/** What other definitions say of an object, which is what stands in the way of removing it. */
export const listDependents = (id: string) => api.get<OntologyDependents>(`${objectPath(id)}/dependents`)

/**
 * Every object that a change to one reaches, the nearest first: what rests on what it means,
 * directly or through others.
 */
export const listImpact = (id: string) => api.get<OntologyRelated[]>(`${objectPath(id)}/impact`)

/** What the definitions say of each other: all of it, or the part within some steps of one object. */
export const getGraph = (focus: string | null, steps: number) =>
  api.get<OntologyGraph>(`/ontology/graph${queryText(focus === null ? {} : { focus, steps })}`)

export const listDomains = () => api.get<OntologyDomain[]>('/ontology/domains')
export const addDomain = (draft: OntologyDomainDraft) => api.post<OntologyDomain>('/ontology/domains', draft)
export const previewAddDomain = (draft: OntologyDomainDraft) => api.post<Preview>('/ontology/domains?preview=true', draft)
export const changeDomain = (draft: OntologyDomainDraft) => api.put<OntologyDomain>(domainPath(draft.id), draft)
export const previewChangeDomain = (draft: OntologyDomainDraft) =>
  api.put<Preview>(`${domainPath(draft.id)}?preview=true`, draft)
export const removeDomain = (id: string) => api.delete<void>(domainPath(id))
export const previewRemoveDomain = (id: string) => api.delete<Preview>(`${domainPath(id)}?preview=true`)

export const listTags = () => api.get<OntologyTag[]>('/ontology/tags')

/**
 * The keys under which answers are cached. Everything of the ontology is under ['ontology']:
 * what one object says shows on the pages of others, so a change makes all of it stale in one go.
 */
export const ontologyKeys = {
  all: ['ontology'] as const,
  overview: ['ontology', 'overview'] as const,
  list: (query: OntologyQuery) => ['ontology', 'objects', query] as const,
  one: (id: string) => ['ontology', 'object', id] as const,
  revisions: (id: string) => ['ontology', 'object', id, 'revisions'] as const,
  ruleRevisions: (id: string) => ['ontology', 'object', id, 'rule-revisions'] as const,
  dependents: (id: string) => ['ontology', 'object', id, 'dependents'] as const,
  impact: (id: string) => ['ontology', 'object', id, 'impact'] as const,
  graph: (focus: string | null, steps: number) => ['ontology', 'graph', focus, steps] as const,
  domains: ['ontology', 'domains'] as const,
  tags: ['ontology', 'tags'] as const,
}
