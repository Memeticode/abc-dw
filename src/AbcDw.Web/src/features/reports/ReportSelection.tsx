import { useInfiniteQuery } from '@tanstack/react-query'
import { useEffect, useId, useState, type KeyboardEvent } from 'react'
import { errorText } from '../../api/client'
import {
  getReportOptions,
  reportKeys,
  type ReportOption,
  type ReportOptionsPage,
  type ReportSource,
  type SelectionKey,
  type SelectionParameter,
} from '../../api/reports'
import { CloseIcon } from '../../components/icons'
import { useDebounced } from '../../components/useDebounced'
import { keysInOrder, settle } from './values'

/** How many of the entities that can be chosen are read at a time. */
const optionsAtATime = 50

/** What an entity is shown as: what stands for it, or its key where nothing does. */
const shownAs = (option: ReportOption) => String(option.label === undefined || option.label === null ? option.key : option.label)

/**
 * One selection of a report, on one line: the entities that are chosen, each with a way to
 * take it out again, a field that finds one more, and a way to clear them all. What is
 * chosen narrows the report by itself once it has been left alone for a moment.
 *
 * The field lists what can be chosen as the server gives it for the report: a page at a
 * time, in the order of what stands for each entity, and only those that have what was
 * typed. Nothing is listed that a page of the report could not show whoever is reading it.
 * A click in the list chooses an entity or takes it out again, and the list stays open for
 * the next one.
 */
export function ReportSelection({
  selection,
  applied,
  onApply,
  source,
  sourceKey,
}: {
  selection: SelectionParameter
  /** The keys that narrow the report now, or undefined when nothing is chosen. */
  applied: SelectionKey[] | undefined
  onApply: (keys: SelectionKey[] | undefined) => void
  source: ReportSource
  sourceKey: string
}) {
  const listId = useId()
  // What is chosen, each as it was listed: the keys are what narrows the report, and the labels what is read here.
  const [chosen, setChosen] = useState<ReportOption[]>(() => (applied ?? []).map((key) => ({ key })))
  // What was typed since the list was opened. Null while the list is closed.
  const [typed, setTyped] = useState<string | null>(null)
  const [active, setActive] = useState(0)
  const open = typed !== null
  const search = useDebounced((typed ?? '').trim(), settle)

  const listed = useInfiniteQuery({
    queryKey: reportKeys.options(sourceKey, selection.id, search),
    queryFn: ({ pageParam }) =>
      getReportOptions(source, {
        parameter: selection.id,
        search: search === '' ? undefined : search,
        offset: pageParam,
        limit: optionsAtATime,
      }),
    initialPageParam: 0,
    getNextPageParam: (last: ReportOptionsPage) => (last.hasMore ? last.offset + last.limit : undefined),
    enabled: open,
    staleTime: 0,
  })
  // What could not be read now is not listed from an earlier reading: why is said in its place.
  const options = listed.isError ? [] : (listed.data?.pages.flatMap((page) => page.options) ?? [])
  const keys = chosen.map((option) => option.key)
  const activeId = open && options[active] !== undefined ? `${listId}-${active}` : undefined

  // The option the keys have reached is kept in sight.
  useEffect(() => {
    if (activeId !== undefined) document.getElementById(activeId)?.scrollIntoView({ block: 'nearest' })
  }, [activeId])

  // What is chosen is applied once it has been left alone for a moment, so that choosing three one after another reads the report once.
  const wanted = JSON.stringify(keysInOrder(keys))
  useEffect(() => {
    const now = JSON.parse(wanted) as SelectionKey[]
    const settled = window.setTimeout(() => onApply(now.length === 0 ? undefined : now), settle)
    return () => window.clearTimeout(settled)
    // oxlint-disable-next-line react-hooks/exhaustive-deps -- only what is chosen starts the wait: applying it does the same whenever it is done
  }, [wanted])

  const toggle = (option: ReportOption) =>
    setChosen((was) => (was.some((each) => each.key === option.key) ? was.filter((each) => each.key !== option.key) : [...was, option]))

  const clear = () => {
    setChosen([])
    setTyped(null)
    onApply(undefined)
  }

  const openList = () => {
    setTyped('')
    setActive(0)
  }

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      if (!open) {
        openList()
      } else if (options.length > 0) {
        const step = event.key === 'ArrowDown' ? 1 : -1
        // Past the last entity that was read, the next ones are read, where there are more.
        if (step === 1 && active === options.length - 1 && listed.hasNextPage && !listed.isFetchingNextPage) void listed.fetchNextPage()
        setActive((was) => Math.min(Math.max(was + step, 0), options.length - 1))
      }
    } else if (event.key === 'Enter' && open) {
      // Enter chooses here, and the list stays for the next one.
      event.preventDefault()
      if (options[active] !== undefined) toggle(options[active])
    } else if (event.key === 'Escape' && open) {
      // Escape closes the list, and nothing the field is in.
      event.preventDefault()
      event.stopPropagation()
      setTyped(null)
    }
  }

  return (
    <div className="report-selection" role="group" aria-label={selection.label}>
      <span className="report-period-label">{selection.label}</span>
      {chosen.length > 0 && (
        <ul className="chips" aria-label="Chosen">
          {chosen.map((option) => (
            <li key={String(option.key)} className="chip" title={shownAs(option) === String(option.key) ? undefined : String(option.key)}>
              <span>{shownAs(option)}</span>
              <button type="button" aria-label={`Take out ${shownAs(option)}`} onClick={() => toggle(option)}>
                <CloseIcon />
              </button>
            </li>
          ))}
        </ul>
      )}
      <div className="combobox">
        <input
          type="text"
          role="combobox"
          aria-label="Find"
          aria-expanded={open}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={activeId}
          autoComplete="off"
          spellCheck={false}
          placeholder={chosen.length === 0 ? 'All' : 'Add…'}
          value={typed ?? ''}
          onChange={(event) => {
            setTyped(event.target.value)
            setActive(0)
          }}
          onClick={() => {
            if (!open) openList()
          }}
          onKeyDown={onKeyDown}
          onBlur={() => setTyped(null)}
        />
        {open && (
          <ul id={listId} className="combobox-list" role="listbox" aria-multiselectable="true" aria-label="To choose from">
            {listed.isPending ? (
              <li className="combobox-note" role="presentation">
                Reading…
              </li>
            ) : listed.isError ? (
              <li className="combobox-note wrong" role="alert">
                {errorText(listed.error)}
              </li>
            ) : (
              options.length === 0 && (
                <li className="combobox-note" role="presentation">
                  {search === '' ? 'There is nothing to choose from.' : 'Nothing has that in its name.'}
                </li>
              )
            )}
            {options.map((option, index) => {
              const isChosen = keys.includes(option.key)
              return (
                <li
                  key={String(option.key)}
                  id={`${listId}-${index}`}
                  role="option"
                  aria-selected={isChosen}
                  className={index === active ? 'active' : undefined}
                  // The field keeps the keyboard while an option is pressed, so the list is still there for the click.
                  onMouseDown={(event) => event.preventDefault()}
                  onMouseEnter={() => setActive(index)}
                  onClick={() => toggle(option)}
                >
                  <span className="report-selection-mark" aria-hidden="true">
                    {isChosen ? '✓' : ''}
                  </span>
                  <span>{shownAs(option)}</span>
                  {shownAs(option) !== String(option.key) && <span className="combobox-detail mono">{String(option.key)}</span>}
                </li>
              )
            })}
            {listed.hasNextPage && !listed.isError && (
              <li className="combobox-note" role="presentation">
                <button
                  type="button"
                  className="button small"
                  disabled={listed.isFetchingNextPage}
                  onMouseDown={(event) => event.preventDefault()}
                  onClick={() => void listed.fetchNextPage()}
                >
                  {listed.isFetchingNextPage ? 'Reading…' : 'Show more'}
                </button>
              </li>
            )}
          </ul>
        )}
      </div>
      {chosen.length > 0 && (
        <button type="button" className="button small" onClick={clear}>
          Clear
        </button>
      )}
    </div>
  )
}
