import type { OntologyObjectKind } from '../../api/ontology'

// The addresses of the Ontology page.

/** The page of an object, whatever its kind: an ID names one object. */
export const objectPathOf = (id: string) => `/ontology/objects/${encodeURIComponent(id)}`

/** What was done to an object, which is a tab of its page. */
export const historyPathOf = (id: string) => `${objectPathOf(id)}?tab=history`

/** The form for changing an object. */
export const changePathOf = (id: string) => `${objectPathOf(id)}/change`

/** The form for an object of one kind that is yet to be registered. */
export const newPathOf = (kind: OntologyObjectKind) => `/ontology/new/${kind.toLowerCase()}`

/** The form for a new rule about one population or relation. */
export const newRulePathOf = (subject: string) => `${newPathOf('Rule')}?about=${encodeURIComponent(subject)}`

/** The form for registering an object that was removed again, which starts from what it said when it went. */
export const registerAgainPathOf = (kind: OntologyObjectKind, id: string) =>
  `${newPathOf(kind)}?again=${encodeURIComponent(id)}`

/** The knowledge domains. */
export const domainsPath = '/ontology/domains'

/** The graph of everything. */
export const graphPath = '/ontology/graph'

/** The part of the graph around one object. */
export const graphPathOf = (focus: string, steps = 1) =>
  `${graphPath}?focus=${encodeURIComponent(focus)}${steps === 1 ? '' : `&steps=${steps}`}`
