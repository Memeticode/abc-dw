import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import {
  getPopulationValues,
  getSegmentValues,
  labelOf,
  semanticKeys,
  type Population,
  type SemanticLayer,
  type SemanticValue,
} from '../../api/semantic'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { fieldsOf } from './inherited'
import { datasetText, valueText } from './mapping'

/** A value of the data in a cell: as it is written, or that there is none. */
const shown = (value: SemanticValue | undefined): ReactNode =>
  value === null || value === undefined ? <span className="null">null</span> : valueText(value)

/** What stands in place of the data of something that names no dataset to read it from. */
function NotMapped({ what }: { what: string }) {
  return (
    <EmptyState title="There is no dataset to read from">
      {what} is not read from a dataset yet. Name its dataset under{' '}
      <Link to={{ search: '?tab=definition' }}>Definition</Link>, with Change, to read its data here.
    </EmptyState>
  )
}

/** The choice of the value of one segment to narrow by, among the values the data has for it, or all members. */
function SegmentChoice({
  population,
  segment,
  value,
  onChoose,
}: {
  population: string
  segment: string
  value: string
  onChoose: (value: string) => void
}) {
  const values = useQuery({
    queryKey: semanticKeys.segmentValues(population, segment),
    queryFn: () => getSegmentValues(population, segment),
    staleTime: 0,
  })
  const texts = (values.data?.values ?? []).filter((each) => each !== null).map(valueText)
  return (
    <label className="segment-choice">
      <span className="mono">{segment}</span>
      <select value={value} onChange={(event) => onChoose(event.target.value)}>
        <option value="">All</option>
        {value !== '' && !texts.includes(value) && <option value={value}>{value}</option>}
        {texts.map((text) => (
          <option key={text} value={text}>
            {text}
          </option>
        ))}
      </select>
      {values.isError && <span className="field-error">Its values could not be read.</span>}
    </label>
  )
}

/**
 * What a population says of its members, read through its mapping: for all of them, or for
 * those with a chosen value of each segment. It is the one row the dataset holds for that
 * choice. Nothing is added up, so a combination the dataset does not hold has no answer.
 */
export function PopulationData({ population, layer }: { population: Population; layer: SemanticLayer }) {
  const mapping = layer.populationMappings.find((each) => each.population === population.id)
  const [at, setAt] = useState<Record<string, string>>({})
  const pairs = (mapping?.segments ?? [])
    .filter((segment) => (at[segment.field] ?? '') !== '')
    .map((segment) => `${segment.field}:${at[segment.field]}`)
  const values = useQuery({
    queryKey: semanticKeys.values(population.id, pairs),
    queryFn: () => getPopulationValues(population.id, pairs),
    enabled: mapping !== undefined,
    placeholderData: keepPreviousData,
    staleTime: 0,
    retry: false,
  })

  if (mapping === undefined) {
    return <NotMapped what={labelOf(population)} />
  }

  // The fields it has from its entity are read through its mapping as its own are.
  const nameOf = new Map(fieldsOf(population, layer).attributes.map(({ field }) => [field.id, field.name]))
  return (
    <div className="tab-content scroll">
      <p className="muted">
        What <span className="mono">{datasetText(mapping.dataset)}</span> holds now for the members that are chosen: one
        row of it, looked up. Nothing is added up, so a combination it does not hold has no answer.
      </p>

      {mapping.segments.length > 0 && (
        <div className="panel fitted segment-choices" role="group" aria-label="The members to ask about">
          {mapping.segments.map((segment) => (
            <SegmentChoice
              key={segment.field}
              population={population.id}
              segment={segment.field}
              value={at[segment.field] ?? ''}
              onChoose={(value) => setAt((was) => ({ ...was, [segment.field]: value }))}
            />
          ))}
        </div>
      )}

      {values.isPending ? (
        <Loading label="Reading the data…" />
      ) : values.isError ? (
        <ErrorNote error={values.error} onRetry={() => values.refetch()} />
      ) : (
        <div className={`panel${values.isPlaceholderData ? ' stale' : ''}`}>
          <table className="grid plain" aria-label={`What ${labelOf(population)} says of these members`}>
            <thead>
              <tr>
                {['Field', 'Name', 'Value'].map((heading) => (
                  <th key={heading} scope="col">
                    <span className="th-label">{heading}</span>
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {mapping.attributes.map((attribute) => (
                <tr key={attribute.field}>
                  <td className="mono">{attribute.field}</td>
                  <td>{nameOf.get(attribute.field) ?? <span className="null">none</span>}</td>
                  <td>{shown(values.data[attribute.field])}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}
