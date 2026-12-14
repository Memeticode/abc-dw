import { useQuery } from '@tanstack/react-query'
import { lazy, Suspense, type ReactNode } from 'react'
import { Link } from 'react-router'
import { listDomains, ontologyKeys, type OntologyObject } from '../../api/ontology'
import { PlusIcon } from '../../components/icons'
import { when } from '../dataTransformation/runText'
import { ObjectLink, ObjectLinks } from './ObjectLink'
import { useOntologyOutlet } from './ontologyOutlet'
import { kindWord, membershipMeaning, relatedBy } from './ontologyText'
import { newRulePathOf } from './paths'

// What shows Markdown is fetched when documentation is shown, so the pages without any do not carry it.
const Markdown = lazy(() => import('../../components/Markdown').then((module) => ({ default: module.Markdown })))

/** One thing a definition says, with what it is called before it. */
function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  )
}

/**
 * What an object says, and what the other objects say of it: its definition as it is
 * registered, its documentation, the rules about it, and where it stands among the
 * populations and the relations. The second half is worked out from the definitions of the
 * others, so none of it is written here and none of it can be changed here.
 */
export function ObjectDefinition({ object }: { object: OntologyObject }) {
  const { definition, links } = object
  const { id, kind } = definition
  const named = relatedBy(object.related)
  const removed = object.removedAt !== null
  // What the knowledge domains are called. The lists on the left read the same answer.
  const domains = useQuery({ queryKey: ontologyKeys.domains, queryFn: listDomains })
  const domainName = (domain: string) => domains.data?.find((each) => each.id === domain)?.name ?? domain
  const { showDomain } = useOntologyOutlet()

  // What it is a subset of through its parents, and what is a subset of it through its children.
  const parents = definition.subsetOf ?? []
  const further = (links?.ancestors ?? []).filter((each) => !parents.includes(each))
  const children = links?.children ?? []
  const deeper = (links?.descendants ?? []).filter((each) => !children.includes(each))

  return (
    <div className="detail-body">
      {removed && (
        <div className="note" role="status">
          <p>
            This {kindWord[kind]} was removed {when(object.removedAt)}
            {object.removedBy && <> by {object.removedBy}</>}. What follows is what it said when it went. Its ID stays
            its own: registering it again continues its history.
          </p>
        </div>
      )}

      {object.notes.length > 0 && (
        <div className="note warning" role="status">
          <p>
            <strong>Worth a second look</strong>
          </p>
          <ul>
            {object.notes.map((note) => (
              <li key={note}>{note}</li>
            ))}
          </ul>
        </div>
      )}

      {definition.statement !== null && (
        <div className="part">
          <h3>Statement</h3>
          <p className="statement leading">{definition.statement}</p>
        </div>
      )}

      <div className="panel facts">
        <dl className="values">
          <Fact label="Name">{definition.name}</Fact>

          {kind === 'Population' && (
            <>
              {definition.singularName !== null && (
                <Fact label="Singular name">
                  {definition.singularName}
                  <p className="muted fact-note">What one of its members is called.</p>
                </Fact>
              )}
              <Fact label="Subset of">
                {parents.length === 0 ? (
                  <span className="muted">No other population</span>
                ) : (
                  <ObjectLinks ids={parents} named={named} />
                )}
                {further.length > 0 && (
                  <>
                    <p className="muted fact-note">And through {parents.length === 1 ? 'it' : 'them'} of</p>
                    <ObjectLinks ids={further} named={named} />
                  </>
                )}
              </Fact>
              {definition.membership !== null && (
                <Fact label="Membership">
                  <strong>{definition.membership}</strong>
                  <p className="muted fact-note">{membershipMeaning[definition.membership]}</p>
                </Fact>
              )}
            </>
          )}

          {kind === 'Relation' && definition.source !== null && definition.target !== null && (
            <>
              <Fact label="Runs from">
                <ObjectLink of={named(definition.source)} />
              </Fact>
              <Fact label="Says of it">
                <span className="mono">{definition.predicate}</span>
              </Fact>
              <Fact label="Runs to">
                <ObjectLink of={named(definition.target)} />
              </Fact>
            </>
          )}

          {kind === 'Rule' && definition.subject !== null && (
            <>
              <Fact label="About">
                <ObjectLink of={named(definition.subject)} />
                {definition.ruleKind !== null && (
                  <p className="muted fact-note">
                    {definition.ruleKind === 'Membership'
                      ? 'A membership rule: it says who the members of the population are.'
                      : 'A relation constraint: it says what must hold for the relation.'}
                  </p>
                )}
              </Fact>
              <Fact label="Refers to">
                {(definition.references ?? []).length === 0 ? (
                  <span className="muted">Nothing else</span>
                ) : (
                  <ObjectLinks ids={definition.references ?? []} named={named} />
                )}
              </Fact>
            </>
          )}

          <Fact label="Knowledge domains">
            {definition.domains.length === 0 ? (
              <span className="muted">None</span>
            ) : (
              <span className="inline-list">
                {definition.domains.map((domain) => (
                  <button
                    key={domain}
                    type="button"
                    className="link-button"
                    title={`Show what is filed under ${domainName(domain)} in the lists on the left`}
                    onClick={() => showDomain(domain)}
                  >
                    {domainName(domain)}
                  </button>
                ))}
              </span>
            )}
          </Fact>
          <Fact label="Tags">
            {definition.tags.length === 0 ? (
              <span className="muted">None</span>
            ) : (
              <span className="mono">{definition.tags.join(', ')}</span>
            )}
          </Fact>
        </dl>
      </div>

      <div className="part">
        <h3>Documentation</h3>
        {definition.documentation === null ? (
          <p className="muted">Nothing was written.</p>
        ) : (
          <div className="panel documentation">
            <Suspense fallback={<p className="muted">Loading…</p>}>
              <Markdown text={definition.documentation} />
            </Suspense>
          </div>
        )}
      </div>

      {links !== null && kind !== 'Rule' && (
        <div className="part">
          <div className="heading-row">
            <h3>Rules</h3>
            <Link className="button small" to={newRulePathOf(id)}>
              <PlusIcon />
              Add a rule
            </Link>
          </div>
          {links.rules.length === 0 ? (
            <p className="muted">No rule is about it.</p>
          ) : (
            <ObjectLinks ids={links.rules} named={named} withStatements />
          )}
        </div>
      )}

      {links !== null && kind === 'Population' && (
        <>
          <div className="two-lists">
            <div className="part">
              <h3>Relations from it</h3>
              {links.outgoingRelations.length === 0 ? (
                <p className="muted">None.</p>
              ) : (
                <ObjectLinks ids={links.outgoingRelations} named={named} />
              )}
            </div>
            <div className="part">
              <h3>Relations to it</h3>
              {links.incomingRelations.length === 0 ? (
                <p className="muted">None.</p>
              ) : (
                <ObjectLinks ids={links.incomingRelations} named={named} />
              )}
            </div>
          </div>

          <div className="part">
            <h3>Subsets</h3>
            {children.length === 0 ? (
              <p className="muted">No population is a subset of it.</p>
            ) : (
              <ObjectLinks ids={children} named={named} />
            )}
            {deeper.length > 0 && (
              <>
                <p className="muted fact-note">And through {children.length === 1 ? 'it' : 'them'}</p>
                <ObjectLinks ids={deeper} named={named} />
              </>
            )}
          </div>
        </>
      )}

      {links !== null && links.referrers.length > 0 && (
        <div className="part">
          <h3>Referred to by</h3>
          <ObjectLinks ids={links.referrers} named={named} withStatements />
        </div>
      )}
    </div>
  )
}
