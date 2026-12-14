import { skipToken, useQuery } from '@tanstack/react-query'
import { useMemo, useState, type ReactNode } from 'react'
import {
  listRevisions,
  listRuleRevisions,
  ontologyKeys,
  type OntologyDefinition,
  type OntologyObject,
  type OntologyRelated,
  type OntologyRevision,
  type OntologyRevisionKind,
} from '../../api/ontology'
import { ErrorNote, Loading } from '../../components/Feedback'
import { diffText } from '../../components/textDiff'
import { listed } from '../dataTransformation/changeText'
import { when } from '../dataTransformation/runText'
import { ObjectLink } from './ObjectLink'
import { kindWord, relatedBy, revisionKindLabel } from './ontologyText'
import { changedParts, partSaid, type DefinitionPart } from './revisionChanges'

/** One time something was done, to the object itself or to a rule about it. */
interface Entry {
  key: string
  revision: OntologyRevision
  /** The entry before it of the same object, when that is among what was read. */
  before: OntologyRevision | null
  /** True for an entry of a rule about the object, which stands among the entries of the object itself. */
  ofRule: boolean
}

/** Each entry of some objects with the entry before it of the same object. */
function withBefore(revisions: readonly OntologyRevision[], ofRule: boolean): Entry[] {
  const known = new Map(revisions.map((revision) => [`${revision.definition.id}/${revision.revision}`, revision]))
  return revisions.map((revision) => ({
    key: `${revision.definition.id}/${revision.revision}`,
    revision,
    before: known.get(`${revision.definition.id}/${revision.revision - 1}`) ?? null,
    ofRule,
  }))
}

/**
 * What was done to an object, the latest first: that it was registered, each change to it,
 * that it was removed, and that it was registered again, with who did it, when, and why. A
 * change shows what it changed, set against what was said before.
 *
 * The rules of a population or a relation are no part of its definition, so its own entries
 * say nothing of them. What was done to the rules about it stands among its own entries, in
 * the order it all happened in, also for the rules that were removed since.
 */
export function ObjectHistory({ object }: { object: OntologyObject }) {
  const { id, kind } = object.definition
  const hasRules = kind !== 'Rule'
  const own = useQuery({ queryKey: ontologyKeys.revisions(id), queryFn: () => listRevisions(id) })
  const ofRules = useQuery({
    queryKey: ontologyKeys.ruleRevisions(id),
    queryFn: hasRules ? () => listRuleRevisions(id) : skipToken,
  })

  const entries = useMemo(
    () =>
      [...withBefore(own.data?.revisions ?? [], false), ...withBefore(ofRules.data?.revisions ?? [], true)].sort(
        (one, other) => other.revision.changeNumber - one.revision.changeNumber,
      ),
    [own.data, ofRules.data],
  )
  const named = useMemo(
    () => relatedBy([...(own.data?.related ?? []), ...(ofRules.data?.related ?? [])]),
    [own.data, ofRules.data],
  )

  if (own.isPending || (hasRules && ofRules.isPending)) {
    return <Loading label="Loading its history…" />
  }

  if (own.isError || ofRules.isError) {
    return (
      <div className="pad">
        <ErrorNote
          error={own.error ?? ofRules.error}
          onRetry={() => void (own.isError ? own.refetch() : ofRules.refetch())}
        />
      </div>
    )
  }

  return (
    <div className="detail-body">
      <p className="field-hint">
        Each time the {kindWord[kind]} was registered, changed, or removed is kept, with who did it and why when that
        was said, and with everything its definition said from then on.
        {hasRules &&
          ' Its rules are objects of their own, so what was done to the rules about it is listed among its own entries.'}
      </p>
      {entries.map((entry, index) => (
        <RevisionEntry
          key={entry.key}
          entry={entry}
          named={named}
          isCurrent={!entry.ofRule && entry.revision.revision === object.revision}
          startsOpen={index === 0}
        />
      ))}
    </div>
  )
}

const kindClasses: Record<OntologyRevisionKind, string> = {
  Registered: 'event-created',
  Changed: 'event-updated',
  Removed: 'event-deleted',
  RegisteredAgain: 'event-undeleted',
}

interface RevisionEntryProps {
  entry: Entry
  /** What is known of an object an entry names, by its ID. */
  named: (id: string) => OntologyRelated
  /** Whether it is the entry the object is at. */
  isCurrent: boolean
  startsOpen: boolean
}

function RevisionEntry({ entry, named, isCurrent, startsOpen }: RevisionEntryProps) {
  const { revision, before, ofRule } = entry
  const { definition } = revision

  // A change is told by what it changed. Everything else is told whole: there is nothing to set it against,
  // or what it says is what the object is from then on.
  const changed = revision.kind === 'Changed' && before !== null ? changedParts(before.definition, definition) : null

  return (
    <details className="panel revision" open={startsOpen}>
      <summary>
        <span className="revision-title">
          <span className={`badge ${kindClasses[revision.kind]}`}>{revisionKindLabel[revision.kind]}</span>
          {ofRule && (
            <span>
              rule <span className="mono">{definition.id}</span>
            </span>
          )}
          {changed !== null && changed.length > 0 && <span>{listed(changed.map((part) => partSaid[part]))}</span>}
          <strong>
            Revision {revision.revision}
            {ofRule && ' of the rule'}
          </strong>
          {isCurrent && <span className="badge ok">Current</span>}
        </span>
        <span className="muted">
          {when(revision.changedAt)}
          {revision.changedBy && <> · {revision.changedBy}</>}
        </span>
      </summary>

      <div className="revision-body">
        {revision.comment && <p className="revision-comment">{revision.comment}</p>}

        {ofRule && (
          <p className="change-log-link">
            A rule about it: <ObjectLink of={named(definition.id)} />
          </p>
        )}

        {revision.kind === 'Removed' ? (
          <>
            <p className="muted">
              It was taken out of the ontology.
              {before !== null && ` Until then it said what revision ${before.revision} says.`}
            </p>
            {definition.statement !== null && <p className="statement">{definition.statement}</p>}
          </>
        ) : changed === null ? (
          <Whole definition={definition} named={named} />
        ) : changed.length === 0 ? (
          <p className="muted">Nothing of it was changed.</p>
        ) : (
          <Changes before={before!} revision={revision} parts={changed} named={named} />
        )}

        <details className="sql">
          <summary>Show the document</summary>
          <pre>{revision.document}</pre>
        </details>
      </div>
    </details>
  )
}

/** Some IDs of objects, each a link to its page, on one line that wraps. */
function Objects({ ids, named }: { ids: readonly string[]; named: (id: string) => OntologyRelated }) {
  return (
    <span className="inline-list">
      {ids.map((id) => (
        <ObjectLink key={id} of={named(id)} />
      ))}
    </span>
  )
}

/** Everything a definition says, as an entry that is not set against another shows it. */
function Whole({ definition, named }: { definition: OntologyDefinition; named: (id: string) => OntologyRelated }) {
  const none = <span className="null">none</span>
  return (
    <>
      {definition.statement !== null && <p className="statement">{definition.statement}</p>}
      <dl className="values">
        <Value label="Name">{definition.name}</Value>
        {definition.singularName !== null && <Value label="Singular name">{definition.singularName}</Value>}
        {definition.subsetOf !== null && (
          <Value label="Subset of">
            {definition.subsetOf.length === 0 ? none : <Objects ids={definition.subsetOf} named={named} />}
          </Value>
        )}
        {definition.membership !== null && <Value label="Membership">{definition.membership}</Value>}
        {definition.source !== null && definition.target !== null && (
          <>
            <Value label="Runs from">
              <ObjectLink of={named(definition.source)} />
            </Value>
            <Value label="Runs to">
              <ObjectLink of={named(definition.target)} />
            </Value>
          </>
        )}
        {definition.subject !== null && (
          <Value label="About">
            <ObjectLink of={named(definition.subject)} />
          </Value>
        )}
        {definition.references !== null && (
          <Value label="Refers to">
            {definition.references.length === 0 ? none : <Objects ids={definition.references} named={named} />}
          </Value>
        )}
        <Value label="Knowledge domains">
          {definition.domains.length === 0 ? none : <span className="mono">{definition.domains.join(', ')}</span>}
        </Value>
        <Value label="Tags">
          {definition.tags.length === 0 ? none : <span className="mono">{definition.tags.join(', ')}</span>}
        </Value>
      </dl>
      <h3>Documentation</h3>
      {definition.documentation === null ? (
        <p className="muted">Nothing was written.</p>
      ) : (
        <pre className="written-text">{definition.documentation}</pre>
      )}
    </>
  )
}

function Value({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  )
}

/** What each part of a definition is called where its change is shown. */
const partLabel: Record<DefinitionPart, string> = {
  name: 'Name',
  singularName: 'Singular name',
  subsetOf: 'Subset of',
  membership: 'Membership',
  subject: 'About',
  statement: 'Statement',
  references: 'Refers to',
  domains: 'Knowledge domains',
  tags: 'Tags',
  documentation: 'Documentation',
}

interface ChangesProps {
  before: OntologyRevision
  revision: OntologyRevision
  /** The parts that say something else than before. */
  parts: DefinitionPart[]
  named: (id: string) => OntologyRelated
}

/**
 * What a change changed, part by part. A word or a name is shown as what it was and what it
 * is, a list as what stayed, came, and went, and the statement and the documentation as text
 * set against the text before.
 */
function Changes({ before, revision, parts, named }: ChangesProps) {
  const was = before.definition
  const is = revision.definition
  const short = parts.filter((part) => part !== 'statement' && part !== 'documentation')

  const asObject = (id: string) => <ObjectLink of={named(id)} />
  const asWord = (word: string) => <span className="mono">{word}</span>

  return (
    <>
      {parts.includes('statement') && (
        <>
          <h3>Statement</h3>
          <TextChange before={was.statement ?? ''} after={is.statement ?? ''} beforeRevision={before.revision} revision={revision.revision} />
        </>
      )}

      {short.length > 0 && (
        <dl className="values">
          {short.map((part) => (
            <Value key={part} label={partLabel[part]}>
              {part === 'name' || part === 'singularName' || part === 'membership' ? (
                <>
                  <span className="old">{was[part]}</span>
                  <span aria-label="changed to"> → </span>
                  <span>{is[part]}</span>
                </>
              ) : part === 'subject' ? (
                <>
                  {was.subject !== null && <span className="old">{was.subject}</span>}
                  <span aria-label="changed to"> → </span>
                  {is.subject !== null && asObject(is.subject)}
                </>
              ) : part === 'subsetOf' || part === 'references' ? (
                <ListChange before={was[part] ?? []} after={is[part] ?? []} show={asObject} />
              ) : part === 'domains' || part === 'tags' ? (
                <ListChange before={was[part]} after={is[part]} show={asWord} />
              ) : null}
            </Value>
          ))}
        </dl>
      )}

      {parts.includes('documentation') && (
        <>
          <h3>Documentation</h3>
          <TextChange
            before={was.documentation ?? ''}
            after={is.documentation ?? ''}
            beforeRevision={before.revision}
            revision={revision.revision}
          />
        </>
      )}
    </>
  )
}

interface ListChangeProps {
  before: readonly string[]
  after: readonly string[]
  show: (item: string) => ReactNode
}

/** A list set against what it was: what stayed as it is, what came underlined, and what went struck through. */
function ListChange({ before, after, show }: ListChangeProps) {
  const gone = before.filter((item) => !after.includes(item))
  const came = after.filter((item) => !before.includes(item))

  if (gone.length === 0 && came.length === 0) {
    return (
      <span className="inline-list">
        <span className="muted">The same, in another order:</span>
        {after.map((item) => (
          <span key={item}>{show(item)}</span>
        ))}
      </span>
    )
  }

  return (
    <span className="inline-list text-diff">
      {after.map((item) => (before.includes(item) ? <span key={item}>{show(item)}</span> : <ins key={item}>{show(item)}</ins>))}
      {gone.map((item) => (
        <del key={item}>{show(item)}</del>
      ))}
      {after.length === 0 && <span className="visually-hidden">none are left</span>}
    </span>
  )
}

interface TextChangeProps {
  before: string
  after: string
  beforeRevision: number
  revision: number
}

/** A text set against the text before it, word by word, with the way to see it as it is alone. */
function TextChange({ before, after, beforeRevision, revision }: TextChangeProps) {
  // What changed is what the entry is about, so the text is set against what it was to begin with.
  const [comparing, setComparing] = useState(true)
  const parts = useMemo(() => (comparing ? diffText(before, after) : null), [comparing, before, after])

  return (
    <>
      <label className="revision-compare">
        <input type="checkbox" checked={comparing} onChange={(event) => setComparing(event.target.checked)} />
        Compare with revision {beforeRevision}
      </label>
      {parts === null ? (
        after === '' ? (
          <p className="muted">Nothing is written.</p>
        ) : (
          <pre className="written-text">{after}</pre>
        )
      ) : (
        <>
          <pre className="written-text text-diff">
            {parts.map((part, index) =>
              part.kind === 'same' ? (
                part.text
              ) : part.kind === 'removed' ? (
                <del key={index}>{part.text}</del>
              ) : (
                <ins key={index}>{part.text}</ins>
              ),
            )}
          </pre>
          <p className="field-hint">
            <del className="sql-diff-key">Struck through</del> was in revision {beforeRevision} and is gone.{' '}
            <ins className="sql-diff-key">Underlined</ins> is new in revision {revision}.
          </p>
        </>
      )}
    </>
  )
}
