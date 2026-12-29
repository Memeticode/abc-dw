import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import { ApiError, errorText } from '../../api/client'
import type { DataKind } from '../../api/dataKinds'
import type { Filter, Sort } from '../../api/references'
import {
  allLabelOf,
  askQueryPage,
  isNoSuchRow,
  labelOf,
  semanticKeys,
  type Entity,
  type PopulationRef,
  type SemanticLayer,
  type SemanticValue,
  type ValueKind,
} from '../../api/semantic'
import { EmptyState, Loading } from '../../components/Feedback'
import { ArrowDownIcon, ArrowUpIcon } from '../../components/icons'
import { Pager } from '../../components/Pager'
import { FilterBar } from '../referenceData/FilterBar'
import { isNumeric } from '../referenceData/values'
import type { SaidField } from './fieldOrder'
import { valueText } from './mapping'
import { columnsOf, filterOf, memberNode, notReadOf, under, type PickedSegment } from './memberQuery'
import { PopulationValues, type Choice } from './PopulationValues'

/** The kind of column that holds values of a kind, which says how they are compared and set in a cell. */
const columnKinds: Record<ValueKind, DataKind> = {
  text: 'String',
  integer: 'Int64',
  number: 'Decimal',
  boolean: 'Boolean',
  date: 'Date',
  dateTime: 'DateTime',
  json: 'JSON',
}

/** A value of the data in a cell: as it is written, or that there is none. */
const shown = (value: SemanticValue | undefined): ReactNode =>
  value === null || value === undefined ? <span className="null">null</span> : valueText(value)

/** What the API lists when a page cannot be read: what is wrong with the query, and what stands between it and the data. */
function reasonsOf(error: unknown): string[] {
  const problem = error instanceof ApiError ? error.problem : null
  return [problem?.diagnostics, problem?.errors].flatMap((listed) =>
    Array.isArray(listed) ? listed.flatMap((each) => (typeof each?.message === 'string' ? [each.message as string] : [])) : [],
  )
}

/**
 * The members of a population, a row for each: every thing of an entity on the page of the
 * entity, and the members of a named population on its own page. They are asked for as a
 * query of the semantic layer, so they are what a report over the same data shows, read with
 * the rights of whoever reads one. A page at a time, in the order of the key or of a field
 * chosen by its heading, all of them or those that meet the filters that are set. A field
 * that leads to another entity shows what stands for the thing it leads to, where that entity
 * names a representation field, and is ordered and filtered by that.
 *
 * A field that a formula works out is a column like any other where the data can be asked for
 * it: what a customer's orders come to is shown, ordered by, and filtered by as its name is.
 * Whether it can is the server's to say. Where it cannot read some of them, those are left
 * out, each with why, and the rest is read without them.
 *
 * Over the members stands what the population says of them, each population field in its
 * place: the two levels of the same definition. An attribute has one value for all of them. A
 * segment offers its values to choose among, and works as a filter: with a value chosen, the
 * members shown are those that have it, and the attributes are worked out over those. Both
 * levels follow the filters that are set and the values that are chosen.
 *
 * A segment that ranks, such as a decile, ranks each member among the members of the
 * population: neither a filter nor another value that is chosen moves a member's rank.
 *
 * @param entity The entity the members are things of.
 * @param source The population whose members are shown.
 * @param called What the members are called together, by which they are counted.
 * @param fields What the population says of its members: its own segments and attributes, and those it has from its entity, in their order.
 */
export function MembersTab({
  entity,
  layer,
  source,
  called,
  fields,
}: {
  entity: Entity
  layer: SemanticLayer
  source: PopulationRef
  called: string | undefined
  fields: SaidField[]
}) {
  const mapping = layer.entityMappings.find((each) => each.entity === entity.id)
  const [pageSize, setPageSize] = useState(50)
  const [page, setPage] = useState(0)
  const [sort, setSort] = useState<Sort | null>(null)
  const [filters, setFilters] = useState<Filter[]>([])
  const [chosen, setChosen] = useState<Record<string, Choice>>({})

  // The values of segments that are chosen, for the segments the population has now.
  const segments = fields.flatMap((field) => (field.type === 'segment' && chosen[field.id] !== undefined ? [field] : []))
  const picked: PickedSegment[] = segments.map((field) => ({ segment: field.id, value: chosen[field.id].value }))
  const choose = (segment: string, choice: Choice | null) => {
    setChosen((was) => {
      const { [segment]: _, ...others } = was
      return choice === null ? others : { ...others, [segment]: choice }
    })
    setPage(0)
  }

  // The fields a formula works out that the server said it cannot read from the data, each with why. They are
  // left out of what is asked from then on, for as long as the layer is what it was when it said so.
  const [refused, setRefused] = useState<{ by: SemanticLayer; fields: Record<string, string> }>({ by: layer, fields: {} })
  const notRead = refused.by === layer ? refused.fields : {}
  const columns = columnsOf(entity, layer).filter((column) => notRead[column.id] === undefined)
  const asked = under(source, picked, memberNode(source, columns, filters, sort))
  const members = useQuery({
    queryKey: semanticKeys.members(source, asked, page * pageSize, pageSize),
    queryFn: () => askQueryPage(asked, page * pageSize, pageSize),
    enabled: mapping !== undefined && columns.length > 0,
    // The page on screen stays while the next one is read, so the table does not flicker.
    placeholderData: keepPreviousData,
    staleTime: 0,
  })

  if (mapping === undefined) {
    return (
      <EmptyState title="There is no dataset to read from">
        {allLabelOf(entity)} are not read from a dataset yet. Name the dataset of the entity under{' '}
        <Link to={`/semantic-layer/entities/${encodeURIComponent(entity.id)}?tab=definition`}>its definition</Link>, with
        Change, to read them here.
      </EmptyState>
    )
  }

  // A page that was refused for fields a formula works out, and for nothing else, is asked for again without them.
  const leftOut = members.isError ? notReadOf(members.error, columns) : null
  if (leftOut !== null) {
    setRefused({ by: layer, fields: { ...notRead, ...leftOut } })
  }

  // Rows can go while a later page is open: a page past the last row says no total, and the first page is read again.
  const total = members.data?.total
  if (members.data !== undefined && !members.isPlaceholderData && page > 0 && members.data.rows.length === 0) {
    setPage(total === undefined ? 0 : Math.max(0, Math.ceil(total / pageSize) - 1))
  }

  // There is nothing to choose among in none or one, so the filters are offered once there are
  // more. Filters that are set stay in sight whatever they leave, so that they can be taken away,
  // and so do the filters while a value of a segment is chosen, which may leave one of many.
  const offerFilters = filters.length > 0 || picked.length > 0 || (total !== undefined && total > 1)
  const filterable = columns.map((column) => ({ name: column.id, dataKind: columnKinds[column.compared?.kind ?? 'json'] }))

  const toggleSort = (field: string) => {
    // Ascending, then descending, then back to the order of the key.
    setSort((current) =>
      current?.column !== field ? { column: field, descending: false } : current.descending ? null : { column: field, descending: true },
    )
    setPage(0)
  }

  // What stands for the things a column holds, as the page says it: the field, or why it is not read.
  const standsFor = new Map((members.data?.columns ?? []).map((column) => [column.id, column.representation]))
  // The kind of what a cell of a column shows: of what stands for a thing where that is read, and of the value otherwise.
  const kindRead = new Map((members.data?.columns ?? []).map((column) => [column.id, column.kind]))
  const kindShown = (id: string, declared: ValueKind): ValueKind => {
    const stands = standsFor.get(id)
    return stands !== undefined && stands.notShown === undefined ? (stands.kind ?? 'text') : (kindRead.get(id) ?? declared)
  }

  // What the values over the members are of, in words: all of them, or those the segments and the filters leave.
  const withValues = segments.map((field) => `${labelOf(field)} ${chosen[field.id].label}`)
  const of =
    withValues.length > 0
      ? `Of those with ${withValues.join(', ')}${filters.length > 0 ? ', that meet the filters' : ''}`
      : filters.length > 0
        ? 'Of those that meet the filters'
        : `Of ${'population' in source ? '' : 'all '}${called ?? 'of them'}`

  return (
    <div className="tab-content">
      <PopulationValues source={source} fields={fields} filter={filterOf(columns, filters)} chosen={chosen} onChoose={choose} of={of} />
      {Object.keys(notRead).length > 0 && (
        <div className="tab-note data-note muted">
          {Object.entries(notRead).map(([field, why]) => (
            <p key={field}>
              <span className="mono">{field}</span> is not shown. {why}
            </p>
          ))}
        </div>
      )}

      {offerFilters && (
        <div className="toolbar">
          <FilterBar
            columns={filterable}
            filters={filters}
            onChange={(next) => {
              setFilters(next)
              setPage(0)
            }}
          />
        </div>
      )}

      {members.isPending ? (
        <Loading label="Reading the data…" />
      ) : members.isError && isNoSuchRow(members.error) ? (
        // Each value that was chosen is one some member has, and no member has them all together.
        <EmptyState title="None has those values together">
          <button type="button" className="button" onClick={() => setChosen({})}>
            Show all
          </button>
        </EmptyState>
      ) : members.isError ? (
        <div className="pad">
          <div className="note error" role="alert">
            <p>{errorText(members.error)}</p>
            {reasonsOf(members.error).length > 0 && (
              <ul>
                {reasonsOf(members.error).map((reason, index) => (
                  <li key={index}>{reason}</li>
                ))}
              </ul>
            )}
            <button type="button" className="button small" onClick={() => void members.refetch()}>
              Try again
            </button>
          </div>
        </div>
      ) : members.data.rows.length === 0 ? (
        filters.length > 0 ? (
          // There are some, and none of them meets the filters, which stay in sight above to be taken away.
          <EmptyState title="None meets the filters">
            <button type="button" className="button" onClick={() => setFilters([])}>
              Clear the filters
            </button>
          </EmptyState>
        ) : (
          <EmptyState title="There are none">
            {'population' in source ? 'The population has no member now.' : 'The dataset holds no row yet.'}
          </EmptyState>
        )
      ) : (
        <div className={`table-wrap${members.isPlaceholderData ? ' stale' : ''}`}>
          <table className="grid" aria-label={`The ${called ?? `things of ${labelOf(entity)}`}`}>
            <thead>
              <tr>
                {columns.map((column) => {
                  const sorted = sort?.column === column.id
                  const stands = standsFor.get(column.id)
                  return (
                    <th
                      key={column.id}
                      scope="col"
                      className={isNumeric(columnKinds[kindShown(column.id, column.kind)]) ? 'num' : undefined}
                      aria-sort={sorted ? (sort.descending ? 'descending' : 'ascending') : undefined}
                    >
                      <button type="button" className="th-button" title={`Sort by ${column.id}`} onClick={() => toggleSort(column.id)}>
                        <span className="mono">{column.id}</span>
                        {column.isKey && <span className="th-kind">key</span>}
                        {column.formula !== undefined && (
                          <span className="th-kind" title={`Worked out as ${column.formula}`}>
                            formula
                          </span>
                        )}
                        {stands !== undefined &&
                          (stands.notShown === undefined ? (
                            <span className="th-kind" title={`Shown by the ${stands.field} of what it leads to`}>
                              {stands.field}
                            </span>
                          ) : (
                            <span className="th-kind" title={`Shown by its key: ${stands.notShown}`}>
                              by key
                            </span>
                          ))}
                        {sorted && (sort.descending ? <ArrowDownIcon /> : <ArrowUpIcon />)}
                      </button>
                    </th>
                  )
                })}
              </tr>
            </thead>
            <tbody>
              {members.data.rows.map((row, index) => (
                // A row is told apart by where it is on the page: its key can be several fields.
                <tr key={index}>
                  {columns.map((column) => {
                    const stands = standsFor.get(column.id)
                    const isShown = stands !== undefined && stands.notShown === undefined && row.shown !== undefined
                    const key = row.values[column.id]
                    return (
                      <td
                        key={column.id}
                        className={isNumeric(columnKinds[kindShown(column.id, column.kind)]) ? 'num' : undefined}
                        // What tells the thing apart stays at hand where something else stands for it.
                        title={isShown && key !== null && key !== undefined ? `Key ${valueText(key)}` : undefined}
                      >
                        {isShown && key !== null && key !== undefined ? shown(row.shown?.[column.id] ?? key) : shown(key)}
                      </td>
                    )
                  })}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {total !== undefined && !members.isError && (
        <Pager
          page={page}
          pageSize={pageSize}
          total={total}
          // They are counted by what they are called together, and as things while they have no such name.
          noun={called ?? 'things'}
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
