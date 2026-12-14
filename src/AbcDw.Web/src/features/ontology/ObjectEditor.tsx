import { skipToken, useQuery, useQueryClient } from '@tanstack/react-query'
import { lazy, Suspense, useId, useMemo, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import {
  changeObject,
  getObject,
  listDomains,
  listImpact,
  listObjects,
  listTags,
  ontologyKeys,
  previewChangeObject,
  previewRegisterObject,
  registerObject,
  type OntologyDefinition,
  type OntologyDraft,
  type OntologyMembership,
  type OntologyObject,
  type OntologyObjectKind,
} from '../../api/ontology'
import { Combobox, type ComboboxOption } from '../../components/Combobox'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronLeftIcon } from '../../components/icons'
import { ManyPicker } from '../../components/ManyPicker'
import { ObjectLinks } from './ObjectLink'
import { isPlainId, kinds, kindWord, membershipMeaning, relatedBy, relationIdOf, suggestId } from './ontologyText'
import { objectPathOf } from './paths'
import { TagsField } from './TagsField'

// The box to write Markdown in and what shows it are fetched when a form opens, so the other pages do not carry them.
const MarkdownEditor = lazy(() =>
  import('../../components/MarkdownEditor').then((module) => ({ default: module.MarkdownEditor })),
)
const Markdown = lazy(() => import('../../components/Markdown').then((module) => ({ default: module.Markdown })))

/** How a plain ID is written, in the words every field for one says. */
const plainIdRule =
  'Lower-case words of letters and digits, joined by single hyphens and starting with a letter, such as sales-order.'

/** What the name of each kind of object is, for the hint under its field. */
const nameHint: Record<OntologyObjectKind, string> = {
  Population: 'What the population is called as a whole, such as Sales Orders.',
  Relation: 'What people call it, such as Customer places Sales Order.',
  Rule: 'What people call it, such as Sales order has one customer.',
}

/**
 * The form for an object that is yet to be registered, of the kind the address names. For an
 * object that was removed and is registered again, it starts from what the object said when
 * it went, and for a rule that is added from the page of what it is about, with that chosen.
 */
export function NewObject() {
  const { kind: word = '' } = useParams()
  const [searchParams] = useSearchParams()
  const kind = kinds.find((each) => each.toLowerCase() === word)
  const again = searchParams.get('again')
  const about = searchParams.get('about')
  const removed = useQuery({
    queryKey: ontologyKeys.one(again ?? ''),
    queryFn: again === null ? skipToken : () => getObject(again),
  })

  if (kind === undefined) {
    return (
      <EmptyState title="There is no such kind of object">The ontology has populations, relations, and rules.</EmptyState>
    )
  }

  if (again !== null && removed.isPending) {
    return <Loading label="Loading what it said…" />
  }

  if (again !== null && removed.isError) {
    return (
      <div className="pad">
        <ErrorNote error={removed.error} onRetry={() => removed.refetch()} />
      </div>
    )
  }

  // Only what was removed is registered again, and as the kind of object it was.
  const from = removed.data !== undefined && removed.data.removedAt !== null && removed.data.definition.kind === kind ? removed.data : null
  return <Editor key={`${kind}/${from?.definition.id ?? ''}/${about ?? ''}`} kind={kind} existing={null} again={from} about={about} />
}

/** The form for changing the object the address names. */
export function ChangeObject() {
  const { id = '' } = useParams()
  const object = useQuery({ queryKey: ontologyKeys.one(id), queryFn: () => getObject(id) })

  if (object.isPending) {
    return <Loading label="Loading the object…" />
  }

  if (object.isError) {
    return (
      <div className="pad">
        <ErrorNote error={object.error} onRetry={() => object.refetch()} />
      </div>
    )
  }

  if (object.data.removedAt !== null) {
    return (
      <EmptyState title="It was removed">
        <p>
          <span className="mono">{id}</span> is no longer in the ontology, so it cannot be changed. It can be
          registered again from its page.
        </p>
        <Link className="button" to={objectPathOf(id)}>
          Go to its page
        </Link>
      </EmptyState>
    )
  }

  // The form is not started afresh when the object is read again: what was typed stays, and
  // the form says when the object has been changed under it.
  return <Editor key={id} kind={object.data.definition.kind} existing={object.data} again={null} about={null} />
}

/** Markdown as it is registered: without empty lines before it and blanks after it, or null when it says nothing. */
function asRegistered(markdown: string): string | null {
  const text = markdown.replace(/\r\n?/g, '\n').replace(/^\n+/, '').trimEnd()
  return text.trim() === '' ? null : text
}

/** Whether a draft says what a definition says already, as far as the form can tell. */
function saysTheSame(draft: OntologyDraft, definition: OntologyDefinition): boolean {
  const inOrder = (items: readonly string[]) => [...items].sort()
  return (
    JSON.stringify([
      draft.name,
      draft.singularName ?? null,
      asRegistered(draft.documentation ?? ''),
      inOrder(draft.domains),
      inOrder(draft.tags),
      draft.subsetOf ?? null,
      draft.membership ?? null,
      draft.statement ?? null,
      draft.references ?? null,
    ]) ===
    JSON.stringify([
      definition.name,
      definition.singularName,
      definition.documentation,
      inOrder(definition.domains),
      inOrder(definition.tags),
      definition.subsetOf,
      definition.membership,
      definition.statement,
      definition.references,
    ])
  )
}

interface EditorProps {
  kind: OntologyObjectKind
  /** The object that is changed, or null for one that is registered. */
  existing: OntologyObject | null
  /** The removed object that is registered again, or null. Its ID is the one it had. */
  again: OntologyObject | null
  /** For a new rule, what it is about to begin with, when the address says so. */
  about: string | null
}

/**
 * Defines an object of the ontology, or changes one. What an ID says cannot be changed
 * afterwards: not the ID, not the two populations a relation runs between, and not what a rule
 * is about. Nothing is registered until the steps have been shown and confirmed.
 */
function Editor({ kind, existing, again, about }: EditorProps) {
  const formId = useId()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const start = existing?.definition ?? again?.definition ?? null
  // The ID is given for an object that is there and for one that comes back. Otherwise it is typed, or follows the name.
  const givenId = start?.id ?? null

  const [name, setName] = useState(start?.name ?? '')
  const [nameTyped, setNameTyped] = useState(start !== null)
  const [singularName, setSingularName] = useState(start?.singularName ?? '')
  const [id, setId] = useState(givenId ?? '')
  const [idTyped, setIdTyped] = useState(false)
  const [documentation, setDocumentation] = useState(start?.documentation ?? '')
  const [showing, setShowing] = useState<'write' | 'preview'>('write')
  const [domains, setDomains] = useState<string[]>(start?.domains ?? [])
  const [tags, setTags] = useState<string[]>(start?.tags ?? [])
  const [subsetOf, setSubsetOf] = useState<string[]>(start?.subsetOf ?? [])
  const [membership, setMembership] = useState<OntologyMembership>(start?.membership ?? 'Constrained')
  const [source, setSource] = useState<string | null>(start?.source ?? null)
  const [predicate, setPredicate] = useState(start?.predicate ?? '')
  const [target, setTarget] = useState<string | null>(start?.target ?? null)
  const [subject, setSubject] = useState<string | null>(start?.subject ?? about)
  const [statement, setStatement] = useState(start?.statement ?? '')
  const [references, setReferences] = useState<string[]>(start?.references ?? [])
  const [comment, setComment] = useState('')
  const [confirming, setConfirming] = useState(false)
  // The revision the form was opened on, which the change says it was made from.
  const [fromRevision] = useState(existing?.revision)

  // What can be named: every object that is there, the knowledge domains, and the tags there are.
  const objects = useQuery({ queryKey: ontologyKeys.list({}), queryFn: () => listObjects() })
  const allDomains = useQuery({ queryKey: ontologyKeys.domains, queryFn: listDomains })
  const allTags = useQuery({ queryKey: ontologyKeys.tags, queryFn: listTags })
  // What rests on an object that is changed, to look at again once it means something else.
  const reached = useQuery({
    queryKey: ontologyKeys.impact(existing?.definition.id ?? ''),
    queryFn: existing === null ? skipToken : () => listImpact(existing.definition.id),
  })

  const relationId =
    givenId ?? (source !== null && target !== null && isPlainId(predicate.trim()) ? relationIdOf(source, predicate.trim(), target) : '')
  const ownId = kind === 'Relation' ? relationId : id.trim()

  const options = useMemo(() => {
    const all = objects.data?.items ?? []
    const option = (each: { id: string; name: string }): ComboboxOption => ({ value: each.id, label: each.id, detail: each.name })
    // A population is no subset of itself, and not of what is a subset of it.
    const below = new Set([ownId, ...(existing?.links?.descendants ?? [])])
    const populations = all.filter((each) => each.kind === 'Population')
    return {
      populations: populations.map(option),
      parents: populations.filter((each) => !below.has(each.id)).map(option),
      subjects: all.filter((each) => each.kind !== 'Rule').map(option),
      // A rule does not refer to itself, and not to what it is about, which it names already.
      references: all.filter((each) => each.id !== ownId && each.id !== subject).map(option),
      // What one member of each population is called, which is what the name of a relation says.
      singularNames: new Map(populations.map((each) => [each.id, each.singularName ?? each.name])),
      taken: new Set(all.map((each) => each.id)),
    }
  }, [objects.data, existing, ownId, subject])
  const domainOptions = useMemo<ComboboxOption[]>(
    () => (allDomains.data ?? []).map((each) => ({ value: each.id, label: each.id, detail: each.name })),
    [allDomains.data],
  )

  // The name of a relation follows what it runs between until one is typed, in what one member of
  // each population is called: `Customer places Sales Order`.
  const suggestedName =
    kind === 'Relation' && source !== null && target !== null && predicate.trim() !== ''
      ? `${options.singularNames.get(source) ?? source} ${predicate.trim().replaceAll('-', ' ')} ${options.singularNames.get(target) ?? target}`
      : ''
  const shownName = kind === 'Relation' && !nameTyped ? suggestedName : name

  const draft: OntologyDraft = {
    kind,
    id: ownId,
    name: shownName.trim(),
    documentation: asRegistered(documentation),
    domains,
    tags,
    ...(kind === 'Population' ? { singularName: singularName.trim(), subsetOf, membership } : {}),
    ...(kind === 'Rule' ? { subject: subject ?? '', statement: statement.trim(), references } : {}),
    ...(fromRevision === undefined ? {} : { fromRevision }),
    comment: comment.trim() === '' ? null : comment.trim(),
  }

  // What the form still needs before the server is asked what registering would do. Everything else is the server's to say.
  const missing = [
    draft.name === '' ? 'a name' : '',
    kind === 'Population' && draft.singularName === '' ? 'a singular name' : '',
    kind !== 'Relation' && draft.id === '' ? 'an ID' : '',
    kind === 'Relation' && source === null ? 'the population it runs from' : '',
    kind === 'Relation' && predicate.trim() === '' ? 'what it says of that population' : '',
    kind === 'Relation' && target === null ? 'the population it runs to' : '',
    kind === 'Rule' && subject === null ? 'what it is about' : '',
    kind === 'Rule' && draft.statement === '' ? 'a statement' : '',
  ].filter((each) => each !== '')
  const idRefused = givenId === null && kind !== 'Relation' && id.trim() !== '' && !isPlainId(id.trim())
  const predicateRefused = givenId === null && predicate.trim() !== '' && !isPlainId(predicate.trim())
  const taken = givenId === null && ownId !== '' && options.taken.has(ownId)
  const unchanged = existing !== null && saysTheSame(draft, existing.definition)
  // The revision the object is at by now, when that is no longer the one the form was opened on.
  const movedOnTo = existing !== null && existing.revision !== fromRevision ? existing.revision : null
  const ready = missing.length === 0 && !idRefused && !predicateRefused && !taken && !unchanged

  const word = kindWord[kind]
  const back = existing ? objectPathOf(existing.definition.id) : again ? objectPathOf(again.definition.id) : '/ontology'

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <Link className="back-link" to={back}>
            <ChevronLeftIcon />
            {existing ? existing.definition.id : again ? again.definition.id : 'Ontology'}
          </Link>
          <div className="detail-title">
            <h2>{existing ? `Change ${existing.definition.id}` : again ? `Register ${again.definition.id} again` : `New ${word}`}</h2>
          </div>
          <p className="muted">
            {kind === 'Population' &&
              'A collection of things the business talks about, such as customers or sales orders. It can be a subset of other populations.'}
            {kind === 'Relation' &&
              'How the members of one population relate to the members of another, such as a customer placing a sales order. Its ID says what it runs between, so that cannot be changed afterwards.'}
            {kind === 'Rule' &&
              'A statement that holds for the members of a population or for what a relation relates. It is words: nothing runs it. What it is about cannot be changed afterwards.'}
            {again && ' It was removed, and comes back under its ID with its history, starting from what it said when it went.'}
          </p>
        </div>
      </header>

      <div className="detail-body editor">
        {movedOnTo !== null && (
          <div className="note warning" role="alert">
            <p>
              <strong>It was changed while this form was open.</strong> The form was opened on revision {fromRevision},
              and the {word} is at revision {movedOnTo} now, so this change will be refused. Keep what you typed
              somewhere, then open the form again to start from what the {word} says now.
            </p>
          </div>
        )}

        {reached.data !== undefined && reached.data.length > 0 && (
          <details className="section">
            <summary>
              <h3>
                A change to it reaches {reached.data.length.toLocaleString()} other{' '}
                {reached.data.length === 1 ? 'object' : 'objects'}
              </h3>
            </summary>
            <div className="section-body">
              <p className="field-hint">
                What rests on what the {word} means, directly or through others, the nearest first. None of it is
                changed along with the {word}: it is listed so that it can be looked at again.
              </p>
              <ObjectLinks ids={reached.data.map((each) => each.id)} named={relatedBy(reached.data)} />
            </div>
          </details>
        )}

        {kind === 'Relation' && (
          <>
            <div className="field-row thirds">
              <div className="field">
                <label htmlFor={`${formId}-source`}>Runs from</label>
                <Combobox
                  id={`${formId}-source`}
                  options={options.populations}
                  value={source}
                  disabled={givenId !== null}
                  placeholder="Choose a population"
                  nothingFound="No population has that in its ID or its name."
                  onChange={setSource}
                />
              </div>
              <div className="field">
                <label htmlFor={`${formId}-predicate`}>Says of it</label>
                <input
                  id={`${formId}-predicate`}
                  type="text"
                  className="mono"
                  value={predicate}
                  disabled={givenId !== null}
                  autoComplete="off"
                  spellCheck={false}
                  placeholder="places"
                  aria-invalid={predicateRefused}
                  onChange={(event) => setPredicate(event.target.value)}
                />
              </div>
              <div className="field">
                <label htmlFor={`${formId}-target`}>Runs to</label>
                <Combobox
                  id={`${formId}-target`}
                  options={options.populations}
                  value={target}
                  disabled={givenId !== null}
                  placeholder="Choose a population"
                  nothingFound="No population has that in its ID or its name."
                  onChange={setTarget}
                />
              </div>
            </div>
            {predicateRefused && <p className="field-error after-row">What it says of the population is written as an ID is. {plainIdRule}</p>}
            <p className="field-hint after-row">
              {givenId !== null ? (
                'The ID says what the relation runs between, so none of the three can be changed. A relation between others is another relation.'
              ) : (
                <>
                  The ID is the three joined by two hyphens:{' '}
                  <span className="mono">{relationId === '' ? 'source--says--target' : relationId}</span>. It cannot be
                  changed later, and neither can the three. A relation may run from a population to itself.
                </>
              )}
            </p>
          </>
        )}

        <div className={kind === 'Relation' ? 'field' : kind === 'Population' ? 'field-row thirds' : 'field-row even'}>
          <div className="field">
            <label htmlFor={`${formId}-name`}>Name</label>
            <input
              id={`${formId}-name`}
              type="text"
              value={shownName}
              maxLength={200}
              onChange={(event) => {
                setName(event.target.value)
                setNameTyped(true)
                // The ID of a rule follows its name until one is typed. That of a population follows its singular name.
                if (kind === 'Rule' && givenId === null && !idTyped) setId(suggestId(event.target.value))
              }}
            />
            <p className="field-hint">{nameHint[kind]} It can be changed at any time.</p>
          </div>
          {kind === 'Population' && (
            <div className="field">
              <label htmlFor={`${formId}-singular-name`}>Singular name</label>
              <input
                id={`${formId}-singular-name`}
                type="text"
                value={singularName}
                maxLength={200}
                onChange={(event) => {
                  setSingularName(event.target.value)
                  // The ID follows what one member is called until one is typed: Sales Order suggests sales-order.
                  if (givenId === null && !idTyped) setId(suggestId(event.target.value))
                }}
              />
              <p className="field-hint">
                What one of its members is called, such as Sales Order. The names of relations say it.
                {givenId === null && ' The ID follows it until one is typed.'}
              </p>
            </div>
          )}
          {kind !== 'Relation' && (
            <div className="field">
              <label htmlFor={`${formId}-id`}>ID</label>
              <input
                id={`${formId}-id`}
                type="text"
                className="mono"
                value={id}
                disabled={givenId !== null}
                autoComplete="off"
                spellCheck={false}
                aria-invalid={idRefused || taken}
                onChange={(event) => {
                  setId(event.target.value)
                  setIdTyped(true)
                }}
              />
              {idRefused ? (
                <p className="field-error">
                  That is not written as an ID. {plainIdRule}{' '}
                  {suggestId(id) !== '' && (
                    <button type="button" className="link-button" onClick={() => setId(suggestId(id))}>
                      Use {suggestId(id)}
                    </button>
                  )}
                </p>
              ) : taken ? (
                <p className="field-error">
                  The ontology has <Link to={objectPathOf(ownId)}>an object with that ID</Link> already. An ID names one
                  object, whatever its kind.
                </p>
              ) : (
                <p className="field-hint">
                  {givenId !== null
                    ? 'The ID is what other objects name it by, so it cannot be changed.'
                    : `${plainIdRule} Other objects name it by its ID, so it cannot be changed later.`}
                </p>
              )}
            </div>
          )}
        </div>
        {kind === 'Relation' && taken && (
          <p className="field-error after-row">
            The ontology has <Link to={objectPathOf(ownId)}>that relation</Link> already.
          </p>
        )}

        {kind === 'Population' && (
          <>
            <div className="field">
              <label htmlFor={`${formId}-parents`}>Subset of</label>
              <ManyPicker
                id={`${formId}-parents`}
                options={options.parents}
                values={subsetOf}
                label="Populations it is a subset of"
                placeholder="Add a population"
                nothingFound="No population that it can be a subset of has that in its ID or its name."
                onChange={setSubsetOf}
              />
              <p className="field-hint">
                Every member of it is a member of each of these. It can have several, and none. What it is a subset of
                through them is worked out and not written here.
              </p>
            </div>

            <div className="field">
              <span className="field-label" id={`${formId}-membership`}>
                Membership
              </span>
              <div className="choice" role="group" aria-labelledby={`${formId}-membership`}>
                {(['Constrained', 'Exact'] as const).map((each) => (
                  <button key={each} type="button" aria-pressed={membership === each} onClick={() => setMembership(each)}>
                    {each}
                  </button>
                ))}
              </div>
              <p className="field-hint">{membershipMeaning[membership]} It is declared, and nobody works out who the members are.</p>
            </div>
          </>
        )}

        {kind === 'Rule' && (
          <>
            <div className="field">
              <label htmlFor={`${formId}-subject`}>About</label>
              <Combobox
                id={`${formId}-subject`}
                options={options.subjects}
                value={subject}
                disabled={existing !== null}
                placeholder="Choose a population or a relation"
                nothingFound="No population or relation has that in its ID or its name."
                onChange={(chosen) => {
                  setSubject(chosen)
                  setReferences((before) => before.filter((each) => each !== chosen))
                }}
              />
              <p className="field-hint">
                {existing !== null
                  ? 'What a rule is about cannot be changed. A rule about something else is another rule.'
                  : 'The one population or relation the rule holds for. A rule about a population says who its members are, and a rule about a relation what must hold for it. It cannot be changed later.'}
              </p>
            </div>

            <div className="field">
              <label htmlFor={`${formId}-statement`}>Statement</label>
              <textarea
                id={`${formId}-statement`}
                rows={3}
                maxLength={2000}
                value={statement}
                placeholder="Every sales order is placed by a customer."
                onChange={(event) => setStatement(event.target.value)}
              />
              <p className="field-hint">What must hold, in one or a few sentences, in the words of the business.</p>
            </div>

            <div className="field">
              <label htmlFor={`${formId}-references`}>Refers to</label>
              <ManyPicker
                id={`${formId}-references`}
                options={options.references}
                values={references}
                label="Objects it refers to"
                placeholder="Add an object"
                nothingFound="No other object has that in its ID or its name."
                onChange={setReferences}
              />
              <p className="field-hint">
                The other populations, relations, and rules the statement speaks of, so that each can be found from
                the other. What the rule is about is not among them.
              </p>
            </div>
          </>
        )}

        <div className="field">
          <div className="heading-row">
            <span className="field-label" id={`${formId}-documentation`}>
              Documentation
            </span>
            <div className="choice" role="group" aria-label="How the documentation is shown">
              <button type="button" aria-pressed={showing === 'write'} onClick={() => setShowing('write')}>
                Write
              </button>
              <button type="button" aria-pressed={showing === 'preview'} onClick={() => setShowing('preview')}>
                Preview
              </button>
            </div>
          </div>
          {showing === 'write' ? (
            <Suspense fallback={<div className="markdown-editor markdown-editor-loading" />}>
              <MarkdownEditor
                labelledBy={`${formId}-documentation`}
                value={documentation}
                placeholder="What it means, how to tell a member from what is none, and what it is easily taken for."
                onChange={setDocumentation}
              />
            </Suspense>
          ) : asRegistered(documentation) === null ? (
            <p className="muted">Nothing is written yet.</p>
          ) : (
            <div className="panel documentation">
              <Suspense fallback={<p className="muted">Loading…</p>}>
                <Markdown text={documentation} />
              </Suspense>
            </div>
          )}
          <p className="field-hint">
            What it means, in Markdown: headings, lists, tables, links, and emphasis. It can be left empty.
          </p>
        </div>

        <div className="field-row even">
          <div className="field">
            <label htmlFor={`${formId}-domains`}>Knowledge domains</label>
            <ManyPicker
              id={`${formId}-domains`}
              options={domainOptions}
              values={domains}
              label="Knowledge domains it is filed under"
              placeholder="Add a knowledge domain"
              nothingFound="No knowledge domain has that in its ID or its name."
              onChange={setDomains}
            />
            <p className="field-hint">
              The subjects it is filed under. A domain is added under Knowledge Domains before anything is filed under it.
            </p>
          </div>
          <div className="field">
            <label htmlFor={`${formId}-tags`}>Tags</label>
            <TagsField id={`${formId}-tags`} tags={tags} known={(allTags.data ?? []).map((each) => each.tag)} onChange={setTags} />
            <p className="field-hint">Plain words of its own to find it by.</p>
          </div>
        </div>

        <div className="field comment-field">
          <label htmlFor={`${formId}-comment`}>
            <span>Why</span>
            <span className="field-kind">Optional</span>
          </label>
          <textarea
            id={`${formId}-comment`}
            rows={2}
            maxLength={2000}
            value={comment}
            placeholder={existing ? 'Why it is changed. It is kept in its history.' : 'Why it is registered. It is kept in its history.'}
            onChange={(event) => setComment(event.target.value)}
          />
        </div>

        {objects.isError && <ErrorNote error={objects.error} onRetry={() => objects.refetch()} />}

        <div className="editor-actions">
          <button type="button" className="button primary" disabled={!ready} onClick={() => setConfirming(true)}>
            {existing ? 'Change…' : 'Register…'}
          </button>
          <Link className="button" to={back}>
            Cancel
          </Link>
          {missing.length > 0 ? (
            <span className="field-hint">It still needs {missing.join(', ')}.</span>
          ) : (
            unchanged && <span className="field-hint">Nothing is changed yet.</span>
          )}
        </div>
      </div>

      {confirming && (
        <ConfirmChangeDialog
          title={existing ? `Change ${word} ${draft.id}` : `Register ${word} ${draft.id}`}
          confirmLabel={existing ? 'Change' : 'Register'}
          confirmWithWarningsLabel={existing ? 'Change all the same' : 'Register all the same'}
          warningsTitle="Worth a second look."
          warningsNote={`The ${word} can be ${existing ? 'changed' : 'registered'} as it is: this is said so that it is not by oversight.`}
          preview={() => (existing ? previewChangeObject(draft) : previewRegisterObject(draft))}
          apply={() => (existing ? changeObject(draft) : registerObject(draft))}
          onClose={() => {
            setConfirming(false)
            // A change that was refused because the object has moved on is followed by reading the object
            // again, so that the form says so, and keeps what was typed.
            if (existing) void queryClient.invalidateQueries({ queryKey: ontologyKeys.one(existing.definition.id), exact: true })
          }}
          onDone={() => {
            void queryClient.invalidateQueries({ queryKey: ontologyKeys.all })
            void navigate(objectPathOf(draft.id))
          }}
        >
          <p>
            {existing
              ? `The change is the next revision of the ${word}. What it said until now stays in its history.`
              : again
                ? `The ${word} comes back under its ID, and its history goes on from where it was removed.`
                : `Registering records the ${word} and that it was registered. Its ID is its own from then on, also once it is removed.`}
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
