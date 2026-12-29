import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import { ApiError, errorText } from '../../api/client'
import type { DataKind } from '../../api/dataKinds'
import type { Filter, Sort } from '../../api/references'
import {
  allLabelOf,
  askMembersPage,
  isNoSuchRow,
  labelOf,
  semanticKeys,
  type Entity,
  type MemberListColumn,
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
import { filterOf, membersAsked, type PickedSegment } from './memberQuery'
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
 * entity, and the members of a named population on its own page. The list is a report the
 * server makes by itself: it writes the query from the definition and reads it in the same
 * request, so the rows are what a report over the same data shows, read with the rights of
 * whoever reads one. A page at a time, in the order of the key or of a field chosen by its
 * heading, all of them or those that meet the filters that are set. A field that leads to
 * another entity shows what stands for the thing it leads to, where that entity names a
 * representation field, and is ordered and filtered by that.
 *
 * Which fields are columns is the server's to say, and nothing here works it out: every
 * field of the entity that has a column or a formula to be read from is one, and a field the
 * data cannot be asked for is left out and named with why. A field that a formula works out
 * is a column like any other: what a customer's orders come to is shown, ordered by, and
 * filtered by as its name is.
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

  // The columns the list last had, which say what a filter on each compares. They are kept apart from the page on
  // screen, so that a filter the server refuses still stands as it was set, to be read and taken away.
  const [listed, setListed] = useState<{ as: string; columns: MemberListColumn[] }>({ as: '', columns: [] })
  const filter = filterOf(listed.columns, filters)
  const asked = membersAsked(source, filter, sort, picked)
  const members = useQuery({
    queryKey: semanticKeys.members(asked, page * pageSize, pageSize),
    queryFn: () => askMembersPage(asked, page * pageSize, pageSize),
    enabled: mapping !== undefined,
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

  // What the list shows is what the server said it shows with the page it gave last.
  if (members.data !== undefined && !members.isPlaceholderData) {
    const as = JSON.stringify(members.data.columns)
    if (as !== listed.as) {
      setListed({ as, columns: members.data.columns })
    }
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
  const filterable = listed.columns.map((column) => ({ name: column.id, dataKind: columnKinds[column.comparedBy?.kind ?? 'json'] }))

  const toggleSort = (field: string) => {
    // Ascending, then descending, then back to the order of the key.
    setSort((current) =>
      current?.column !== field ? { column: field, descending: false } : current.descending ? null : { column: field, descending: true },
    )
    setPage(0)
  }

  // The kind of what a cell of a column shows: of what stands for a thing where that is read, and of the value otherwise.
  const kindShown = (column: MemberListColumn): ValueKind => {
    const stands = column.representation
    return stands !== undefined && stands.notShown === undefined ? (stands.kind ?? 'text') : (column.kind ?? 'text')
  }

  // The fields the list left out because the data cannot be asked for them, each with why.
  const leftOut = members.data?.leftOut ?? []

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
      <PopulationValues source={source} fields={fields} filter={filter} chosen={chosen} onChoose={choose} of={of} />
      {leftOut.length > 0 && (
        <div className="tab-note data-note muted">
          {leftOut.map((left) => (
            // Where it was to be read is at hand for those the server tells it to.
            <p key={left.field} title={left.physical}>
              <span className="mono">{left.field}</span> is not shown. {left.message}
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
                {members.data.columns.map((column) => {
                  const sorted = sort?.column === column.id
                  const stands = column.representation
                  return (
                    <th
                      key={column.id}
                      scope="col"
                      className={isNumeric(columnKinds[kindShown(column)]) ? 'num' : undefined}
                      aria-sort={sorted ? (sort.descending ? 'descending' : 'ascending') : undefined}
                    >
                      <button type="button" className="th-button" title={`Sort by ${column.id}`} onClick={() => toggleSort(column.id)}>
                        <span className="mono">{column.id}</span>
                        {column.key && <span className="th-kind">key</span>}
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
                  {members.data.columns.map((column) => {
                    const stands = column.representation
                    const isShown = stands !== undefined && stands.notShown === undefined && row.shown !== undefined
                    const key = row.values[column.id]
                    return (
                      <td
                        key={column.id}
                        className={isNumeric(columnKinds[kindShown(column)]) ? 'num' : undefined}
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
