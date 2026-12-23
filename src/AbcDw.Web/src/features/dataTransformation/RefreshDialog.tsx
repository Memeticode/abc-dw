import { useMutation, useQuery } from '@tanstack/react-query'
import { useState, type FormEvent } from 'react'
import {
  getWholeGraph,
  listTransformations,
  startRefresh,
  transformationKeys,
  type RefreshRun,
  type RefreshType,
} from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { SearchIcon } from '../../components/icons'
import { planRefresh } from './refreshPlan'

interface RefreshDialogProps {
  /** The transformations that are chosen when it opens: the ones that are named, or every one there is. */
  chosenAtFirst: string[] | 'all'
  onClose: () => void
  /** Called with the run once it has been recorded as started. */
  onStarted: (run: RefreshRun) => void
}

/**
 * Asks which transformations to refresh and how, and starts one run for them: those that are
 * chosen, with what they read and what reads them where that is asked, each after the ones
 * among them that it reads. It asks whether to refresh incrementally, which is what it offers
 * first, or by a reload. It shows what the run will refresh, in that order, before it is started.
 */
export function RefreshDialog({ chosenAtFirst, onClose, onStarted }: RefreshDialogProps) {
  const transformations = useQuery({ queryKey: transformationKeys.all, queryFn: listTransformations })
  const graph = useQuery({ queryKey: transformationKeys.graphNow, queryFn: getWholeGraph })

  // What is chosen is what the dialog was opened with, until something is ticked or cleared.
  const [changed, setChanged] = useState<ReadonlySet<string> | null>(null)
  const [search, setSearch] = useState('')
  const [withUpstream, setWithUpstream] = useState(false)
  const [withDownstream, setWithDownstream] = useState(false)
  const [type, setType] = useState<RefreshType>('Incremental')

  const all = transformations.data ?? []
  const chosen: ReadonlySet<string> =
    changed ?? new Set(chosenAtFirst === 'all' ? all.map((each) => each.id) : chosenAtFirst)
  const planned = graph.data === undefined ? null : planRefresh(graph.data, chosen, withUpstream, withDownstream)

  const start = useMutation({
    mutationFn: () => startRefresh({ transformationIds: [...chosen], withUpstream, withDownstream, type }),
    onSuccess: onStarted,
  })

  const wanted = search.trim().toLowerCase()
  const shown = all.filter(
    (each) => each.id.toLowerCase().includes(wanted) || (each.name ?? '').toLowerCase().includes(wanted),
  )
  const choose = (ids: string[], on: boolean) => {
    const now = new Set(chosen)
    for (const id of ids) {
      if (on) now.add(id)
      else now.delete(id)
    }
    setChanged(now)
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (chosen.size > 0) start.mutate()
  }

  const count = planned?.plan.length ?? chosen.size

  return (
    <Dialog title="Refresh transformations" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {transformations.isPending ? (
            <Loading label="Loading transformations…" />
          ) : transformations.isError ? (
            <ErrorNote error={transformations.error} onRetry={() => transformations.refetch()} />
          ) : all.length === 0 ? (
            <p className="muted">There are no transformations yet.</p>
          ) : (
            <>
              <label className="search choose-search">
                <SearchIcon />
                <input
                  type="search"
                  placeholder="Find a transformation"
                  aria-label="Find a transformation"
                  value={search}
                  onChange={(event) => setSearch(event.target.value)}
                />
              </label>
              <div className="choose-bar">
                <span className="muted">
                  {chosen.size} of {all.length} chosen
                </span>
                <span>
                  <button type="button" className="link-button" onClick={() => choose(shown.map((each) => each.id), true)}>
                    Choose all{wanted === '' ? '' : ' shown'}
                  </button>
                  <button type="button" className="link-button" disabled={chosen.size === 0} onClick={() => setChanged(new Set())}>
                    Clear
                  </button>
                </span>
              </div>
              {shown.length === 0 ? (
                <p className="muted">No transformation has that in its name.</p>
              ) : (
                <ul className="choose-list">
                  {shown.map((each) => (
                    <li key={each.id}>
                      <label>
                        <input
                          type="checkbox"
                          checked={chosen.has(each.id)}
                          onChange={(event) => choose([each.id], event.target.checked)}
                        />
                        <span className="mono">{each.id}</span>
                        {each.name && <span className="muted">{each.name}</span>}
                      </label>
                    </li>
                  ))}
                </ul>
              )}

              <label className="check-field choose-option">
                <input type="checkbox" checked={withUpstream} onChange={(event) => setWithUpstream(event.target.checked)} />
                <span>
                  Include upstream{' '}
                  <span className="muted">· first, every transformation they read, directly or through others</span>
                </span>
              </label>
              <label className="check-field choose-option">
                <input
                  type="checkbox"
                  checked={withDownstream}
                  onChange={(event) => setWithDownstream(event.target.checked)}
                />
                <span>
                  Include downstream{' '}
                  <span className="muted">· afterwards, every transformation that reads them, directly or through others</span>
                </span>
              </label>

              <fieldset className="choose-type">
                <legend>Type</legend>
                <label className="check-field choose-option">
                  <input type="radio" name="refresh-type" checked={type === 'Incremental'} onChange={() => setType('Incremental')} />
                  <span>
                    Incremental{' '}
                    <span className="muted">
                      · adds and changes the rows the incremental SQL of a transformation lets through, and deletes none.
                      A transformation without incremental SQL is reloaded, and so is one whose table is empty or whose
                      definition changed since its last refresh
                    </span>
                  </span>
                </label>
                <label className="check-field choose-option">
                  <input type="radio" name="refresh-type" checked={type === 'Reload'} onChange={() => setType('Reload')} />
                  <span>
                    Reload{' '}
                    <span className="muted">
                      · brings each table to exactly what its SQL returns: rows are added, changed, and deleted
                    </span>
                  </span>
                </label>
              </fieldset>
              <p className="field-hint">
                Either way a table is changed in one transaction, and a table whose load fails keeps its rows.
              </p>

              <h3>What the run refreshes</h3>
              {chosen.size === 0 ? (
                <p className="muted">Choose at least one transformation.</p>
              ) : graph.isError ? (
                <p className="muted">What the run covers could not be worked out here. The run works it out as it starts.</p>
              ) : planned === null ? (
                <Loading label="Working out what the run covers…" />
              ) : (
                <>
                  <ol className="refresh-plan">
                    {planned.plan.map((each) => (
                      <li key={each.id}>
                        <span className="mono">{each.id}</span>
                        {each.as !== 'chosen' && <span className="muted"> · {each.as}</span>}
                      </li>
                    ))}
                  </ol>
                  <p className="field-hint">
                    Each after the ones it reads.
                    {planned.everything && ' That is every transformation there is.'}
                  </p>
                </>
              )}
              {start.isError && <ErrorNote error={start.error} />}
            </>
          )}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={chosen.size === 0 || start.isPending}>
            {start.isPending
              ? 'Starting…'
              : chosen.size === 0
                ? 'Refresh'
                : `Refresh ${count} ${count === 1 ? 'transformation' : 'transformations'}`}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
