import { useQuery } from '@tanstack/react-query'
import { useId } from 'react'
import { ApiError, errorText } from '../../api/client'
import {
  askQueryPage,
  isNoSuchRow,
  labelOf,
  semanticKeys,
  type PopulationRef,
  type PopulationSegmentField,
  type SemanticValue,
} from '../../api/semantic'
import type { SaidField } from './fieldOrder'
import { valueText } from './mapping'
import { saidNode, segmentValuesQuery, under, type PickedSegment } from './memberQuery'

/** What the API lists when a page cannot be read: what is wrong with the query, and what stands between it and the data. */
function reasonsOf(error: unknown): string[] {
  const problem = error instanceof ApiError ? error.problem : null
  return [problem?.diagnostics, problem?.errors].flatMap((listed) =>
    Array.isArray(listed) ? listed.flatMap((each) => (typeof each?.message === 'string' ? [each.message as string] : [])) : [],
  )
}

/** A value of a segment that was chosen, with the words it is shown by. */
export interface Choice {
  value: SemanticValue
  label: string
}

/** The most values of a segment that are offered to choose among. */
const mostChoices = 200

/** A value of a segment in words: what stands for it, and that there is none where a member has nothing for the segment. */
const choiceLabel = (value: SemanticValue | undefined) => (value === null || value === undefined ? '(none)' : valueText(value))

/**
 * A segment as the choice of one of its values: all the members, or those that have the
 * value chosen. The values are the ones the entities of the population have, asked of the data
 * and listed in their order, with the members that have none as a value of
 * their own. A segment with no formula has nothing that tells which value a member has, and
 * offers none.
 */
function SegmentChoice({
  source,
  field,
  chosen,
  onChoose,
}: {
  source: PopulationRef
  field: PopulationSegmentField
  chosen: Choice | undefined
  onChoose: (choice: Choice | null) => void
}) {
  const id = useId()
  const isWorked = field.expression !== undefined
  const values = useQuery({
    queryKey: semanticKeys.choices(source, field.id),
    queryFn: () => askQueryPage(segmentValuesQuery(source, field.id), 0, mostChoices, false),
    enabled: isWorked,
    staleTime: 0,
  })

  // A value is told by what the page gave as the identity of its row, which is sent back as it came.
  const said = (value: SemanticValue) => JSON.stringify(value)
  const choices: Choice[] = (values.data?.rows ?? []).map((row) => ({
    value: row.identity[field.id] ?? null,
    label: choiceLabel(row.shown?.value ?? row.values.value),
  }))
  const why = !isWorked
    ? 'It has no formula yet, so nothing tells which value each one has.'
    : values.isError
      ? [`Its values could not be read. ${errorText(values.error)}`, ...reasonsOf(values.error)].join(' ')
      : (field.description ?? field.expression)

  return (
    <div className={`population-segment${chosen ? ' chosen' : ''}`} title={why}>
      <label htmlFor={id}>{labelOf(field)}</label>
      <select
        id={id}
        value={chosen ? said(chosen.value) : ''}
        disabled={!isWorked || values.isPending || values.isError}
        onChange={(event) =>
          onChoose(event.target.value === '' ? null : (choices.find((each) => said(each.value) === event.target.value) ?? chosen ?? null))
        }
      >
        <option value="">{!isWorked ? '—' : values.isPending ? '…' : values.isError ? '?' : 'All'}</option>
        {/* A value that was chosen and is no longer listed is still shown, so that what narrows the members is seen. */}
        {chosen && !choices.some((each) => said(each.value) === said(chosen.value)) && (
          <option value={said(chosen.value)}>{chosen.label}</option>
        )}
        {choices.map((each) => (
          <option key={said(each.value)} value={said(each.value)}>
            {each.label}
          </option>
        ))}
        {values.data?.hasMore && <option disabled>Only the first {mostChoices} values are listed</option>}
      </select>
    </div>
  )
}

/**
 * What a population says of all its entities, each field in the order the definition has them: the
 * level above the members themselves. An attribute stands with its one value for all of
 * them, worked out by a query of the semantic layer, and a subset with how many of them it
 * holds, counted by the same query. A segment stands as the choice of one of its values, which
 * narrows the members that are shown, and with them what every attribute is worked out over
 * and every subset is counted among: the segments work as filters. A field that a formula
 * works out has a value. One without has nothing to be worked out from yet, and has none.
 *
 * @param fields The segments, subsets, and attributes the population says of all its entities.
 * @param filter The condition the members shown meet, as a formula, or nothing when all are shown.
 * @param chosen The value chosen of each segment that has one chosen, by the ID of the segment.
 * @param of What the values are of, in words.
 */
export function PopulationValues({
  source,
  fields,
  filter,
  chosen,
  onChoose,
  of,
}: {
  source: PopulationRef
  fields: SaidField[]
  filter: string | undefined
  chosen: Record<string, Choice>
  onChoose: (segment: string, choice: Choice | null) => void
  of: string
}) {
  // What a query works out: one value, from a formula. A list or a map is not read yet.
  const attributes = fields.flatMap((field) => (field.type === 'attribute' ? [field] : []))
  const worked = attributes.filter((field) => field.expression !== undefined && field.forms.length === 0)
  // A subset is some of the members, and is asked for how many of those shown it holds.
  const counted = fields.flatMap((field) => (field.type === 'subset' ? [field] : []))
  const picked: PickedSegment[] = fields.flatMap((field) =>
    field.type === 'segment' && chosen[field.id] !== undefined ? [{ segment: field.id, value: chosen[field.id].value }] : [],
  )
  const asked = under(
    source,
    picked,
    saidNode(
      source,
      worked.map((field) => field.id),
      counted.map((field) => field.id),
      filter,
    ),
  )
  const said = useQuery({
    queryKey: semanticKeys.said(source, asked),
    queryFn: () => askQueryPage(asked, 0, 1, false),
    enabled: worked.length + counted.length > 0,
    staleTime: 0,
  })

  if (fields.length === 0) {
    return null
  }

  // Where no member has the values chosen together, there is nothing to work a value out over.
  const isNone = said.isError && isNoSuchRow(said.error)
  const values = said.data?.rows[0]?.values
  const isWorked = new Set([...worked, ...counted].map((field) => field.id))
  return (
    <div className="population-values" role="group" aria-label="Population fields">
      <p className="population-values-of muted">
        {of}
        {picked.length > 0 && (
          <>
            {' · '}
            <button type="button" className="link-button" onClick={() => picked.forEach((each) => onChoose(each.segment, null))}>
              Show all
            </button>
          </>
        )}
      </p>
      <div className="population-values-list">
        {fields.map((field) => {
          if (field.type === 'segment') {
            return (
              <SegmentChoice
                key={`segment ${field.id}`}
                source={source}
                field={field}
                chosen={chosen[field.id]}
                onChoose={(choice) => onChoose(field.id, choice)}
              />
            )
          }

          const value = values?.[field.id]
          return (
            <figure key={`${field.type} ${field.id}`} aria-label={labelOf(field)} title={field.description ?? field.expression}>
              <figcaption>{labelOf(field)}</figcaption>
              {!isWorked.has(field.id) ? (
                <p className="population-value muted" title="It has no formula yet, so there is nothing to work it out from.">
                  —
                </p>
              ) : said.isPending ? (
                <p className="population-value muted" role="status">
                  …
                </p>
              ) : isNone ? (
                <p className="population-value null">none</p>
              ) : said.isError ? (
                <p className="population-value muted">?</p>
              ) : value === null || value === undefined ? (
                <p className="population-value null">none</p>
              ) : (
                <p className="population-value">{valueText(value)}</p>
              )}
            </figure>
          )
        })}
      </div>
      {said.isError && !isNone && (
        <div className="note error" role="alert">
          <p>The population fields could not be worked out. {errorText(said.error)}</p>
          {reasonsOf(said.error).length > 0 && (
            <ul>
              {reasonsOf(said.error).map((reason, index) => (
                <li key={index}>{reason}</li>
              ))}
            </ul>
          )}
          <button type="button" className="button small" onClick={() => void said.refetch()}>
            Try again
          </button>
        </div>
      )}
    </div>
  )
}
