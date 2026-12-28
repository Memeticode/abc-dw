import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import type { DataKind } from '../../api/dataKinds'
import type { Filter, Sort } from '../../api/references'
import {
  getPopulationValues,
  getSegmentValues,
  getThings,
  labelOf,
  semanticKeys,
  type Entity,
  type Population,
  type SemanticLayer,
  type SemanticValue,
  type ValueKind,
} from '../../api/semantic'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ArrowDownIcon, ArrowUpIcon } from '../../components/icons'
import { Pager } from '../../components/Pager'
import { FilterBar } from '../referenceData/FilterBar'
import { isNumeric, isSortable } from '../referenceData/values'
import { fieldsOf } from './inherited'
import { datasetText, valueText } from './mapping'

/** A value of the data in a cell: as it is written, or that there is none. */
const shown = (value: SemanticValue | undefined): ReactNode =>
  value === null || value === undefined ? <span className="null">null</span> : valueText(value)

/** What stands in place of the data of something that has no mapping to read it through. */
function NotMapped({ what }: { what: string }) {
  return (
    <EmptyState title="There is no mapping to read through">
      {what} is not mapped to a dataset yet. <Link to={{ search: '?tab=mapping' }}>Map it</Link> to read its data here.
    </EmptyState>
  )
}

/** The kind of column that holds values of a kind, which says how they are compared, sorted, and set in a cell. */
const columnKinds: Record<ValueKind, DataKind> = {
  text: 'String',
  integer: 'Int64',
  number: 'Decimal',
  boolean: 'Boolean',
  date: 'Date',
  dateTime: 'DateTime',
  json: 'JSON',
}

/**
 * The kind of value a field is read as: its own for an attribute field, and for a relation
 * field that of the one value that tells the things it leads to apart, which is what the
 * dataset holds for it. Text when that cannot be told, which the server then settles.
 */
function kindReadOf(entity: Entity, field: string, layer: SemanticLayer, seen: ReadonlySet<string> = new Set()): ValueKind {
  const attribute = entity.attributeFields.find((each) => each.id === field)
  if (attribute !== undefined) return attribute.kind
  const relation = entity.relationFields.find((each) => each.id === field)
  const target = layer.entities.find((each) => each.id === relation?.target)
  // One that leads back to where it started cannot be told, and neither can one told apart by several values.
  return target === undefined || target.keyFields.length !== 1 || seen.has(target.id)
    ? 'text'
    : kindReadOf(target, target.keyFields[0], layer, new Set([...seen, entity.id]))
}

/**
 * The things of an entity, read through its mapping: a page at a time, with the value of each
 * field the mapping reads, in the order of their key or in the order of a field that is
 * chosen by its heading, all of them or those that meet the filters that are set. The rows are
 * the dataset's, so they are read anew each time.
 */
export function EntityData({ entity, layer }: { entity: Entity; layer: SemanticLayer }) {
  const mapping = layer.entityMappings.find((each) => each.entity === entity.id)
  const [pageSize, setPageSize] = useState(50)
  const [page, setPage] = useState(0)
  const [sort, setSort] = useState<Sort | null>(null)
  const [filters, setFilters] = useState<Filter[]>([])
  const request = { limit: pageSize, offset: page * pageSize, sort, filters }
  const things = useQuery({
    queryKey: semanticKeys.things(entity.id, request),
    queryFn: () => getThings(entity.id, request),
    enabled: mapping !== undefined,
    // The page on screen stays while the next one is read, so the table does not flicker.
    placeholderData: keepPreviousData,
    staleTime: 0,
  })

  if (mapping === undefined) {
    return <NotMapped what={labelOf(entity)} />
  }

  // Things can go while a later page is open. The page is then moved back to the new last page.
  const total = things.data?.total
  if (total !== undefined && !things.isPlaceholderData && page > 0 && page * pageSize >= total) {
    setPage(Math.max(0, Math.ceil(total / pageSize) - 1))
  }

  const keys = new Set(entity.keyFields)
  // The fields the mapping reads, each with the kind of column its values are compared and sorted as.
  const fields = mapping.core.fields.map((each) => ({
    name: each.field,
    dataKind: columnKinds[kindReadOf(entity, each.field, layer)],
  }))

  // There is nothing to choose among in none or one, so the filters are offered once there are
  // more. Filters that are set stay in sight whatever they leave, so that they can be taken away.
  const offerFilters = filters.length > 0 || (total !== undefined && total > 1)

  const toggleSort = (field: string) => {
    // Ascending, then descending, then back to the order of the key.
    setSort((current) =>
      current?.column !== field ? { column: field, descending: false } : current.descending ? null : { column: field, descending: true },
    )
    setPage(0)
  }

  return (
    <div className="tab-content">
      <p className="tab-note data-note muted">
        Each {labelOf(entity)} as <span className="mono">{datasetText(mapping.core.dataset)}</span> holds it now, in the
        order of its key, or of the field whose heading is chosen. A field that leads to another entity shows the key of
        the thing it leads to.
      </p>

      {offerFilters && (
        <div className="toolbar">
          <FilterBar
            columns={fields}
            filters={filters}
            onChange={(next) => {
              setFilters(next)
              setPage(0)
            }}
          />
        </div>
      )}

      {things.isPending ? (
        <Loading label="Reading the data…" />
      ) : things.isError ? (
        <div className="pad">
          <ErrorNote error={things.error} onRetry={() => things.refetch()} />
        </div>
      ) : things.data.things.length === 0 ? (
        filters.length > 0 ? (
          // There are some, and none of them meets the filters, which stay in sight above to be taken away.
          <EmptyState title="None meets the filters">
            <button type="button" className="button" onClick={() => setFilters([])}>
              Clear the filters
            </button>
          </EmptyState>
        ) : (
          <EmptyState title="The dataset holds no row">There is nothing of this entity to read yet.</EmptyState>
        )
      ) : (
        <div className={`table-wrap${things.isPlaceholderData ? ' stale' : ''}`}>
          <table className="grid" aria-label={`The things of ${labelOf(entity)}`}>
            <thead>
              <tr>
                {fields.map((field) => {
                  const sorted = sort?.column === field.name
                  return (
                    <th
                      key={field.name}
                      scope="col"
                      className={isNumeric(field.dataKind) ? 'num' : undefined}
                      aria-sort={sorted ? (sort.descending ? 'descending' : 'ascending') : undefined}
                    >
                      <button
                        type="button"
                        className="th-button"
                        disabled={!isSortable(field.dataKind)}
                        title={isSortable(field.dataKind) ? `Sort by ${field.name}` : undefined}
                        onClick={() => toggleSort(field.name)}
                      >
                        <span className="mono">{field.name}</span>
                        {keys.has(field.name) && <span className="th-kind">key</span>}
                        {sorted && (sort.descending ? <ArrowDownIcon /> : <ArrowUpIcon />)}
                      </button>
                    </th>
                  )
                })}
              </tr>
            </thead>
            <tbody>
              {things.data.things.map((thing, index) => (
                // A thing is told apart by where it is on the page: its key can be several fields.
                <tr key={index}>
                  {fields.map((field) => (
                    <td key={field.name} className={isNumeric(field.dataKind) ? 'num' : undefined}>
                      {shown(thing[field.name])}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {total !== undefined && !things.isError && (
        <Pager
          page={page}
          pageSize={pageSize}
          total={total}
          // They are counted by what they are called together, and as things while they have no such name.
          noun={entity.universalPopulation?.name ?? 'things'}
          onPage={setPage}
          onPageSize={(size) => {
            setPageSize(size)
            setPage(0)
          }}
        />
      )}
    </div>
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
