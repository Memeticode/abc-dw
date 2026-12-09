import { useMutation, useQuery } from '@tanstack/react-query'
import { useState, type FormEvent } from 'react'
import { listTransformations, startRefresh, transformationKeys, type RefreshRun } from '../../api/transformations'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { SearchIcon } from '../../components/icons'

interface RefreshSelectionDialogProps {
  /** Whether the tables are to be emptied first, as the page had it when the dialog was opened. */
  reload: boolean
  onClose: () => void
  /** Called with the run once it has been recorded as started. */
  onStarted: (run: RefreshRun) => void
}

/**
 * Asks which transformations to refresh, and starts one run for those that are chosen: each
 * after the ones among them that it depends on, and, when asked, after every transformation
 * any of them depends on. A run of several that were chosen is a partial one, unless they
 * are all there are, which makes it a full one.
 */
export function RefreshSelectionDialog({ reload: reloadAtFirst, onClose, onStarted }: RefreshSelectionDialogProps) {
  const transformations = useQuery({ queryKey: transformationKeys.all, queryFn: listTransformations })
  const [chosen, setChosen] = useState<ReadonlySet<string>>(new Set())
  const [search, setSearch] = useState('')
  const [withUpstream, setWithUpstream] = useState(false)
  const [reload, setReload] = useState(reloadAtFirst)

  const start = useMutation({
    mutationFn: () => startRefresh({ transformationIds: [...chosen], withUpstream, reload }),
    onSuccess: onStarted,
  })

  const wanted = search.trim().toLowerCase()
  const shown = (transformations.data ?? []).filter(
    (each) => each.id.toLowerCase().includes(wanted) || (each.name ?? '').toLowerCase().includes(wanted),
  )
  const choose = (ids: string[], on: boolean) =>
    setChosen((was) => {
      const now = new Set(was)
      for (const id of ids) {
        if (on) now.add(id)
        else now.delete(id)
      }
      return now
    })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (chosen.size > 0) start.mutate()
  }

  return (
    <Dialog title="Refresh some transformations" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          {transformations.isPending ? (
            <Loading label="Loading transformations…" />
          ) : transformations.isError ? (
            <ErrorNote error={transformations.error} onRetry={() => transformations.refetch()} />
          ) : transformations.data.length === 0 ? (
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
                  {chosen.size} of {transformations.data.length} chosen
                </span>
                <span>
                  <button type="button" className="link-button" onClick={() => choose(shown.map((each) => each.id), true)}>
                    Choose all{wanted === '' ? '' : ' shown'}
                  </button>
                  <button type="button" className="link-button" disabled={chosen.size === 0} onClick={() => setChosen(new Set())}>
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

              <label
                className="check-field choose-option"
                title="Refresh every transformation the chosen ones depend on first, directly or through others."
              >
                <input type="checkbox" checked={withUpstream} onChange={(event) => setWithUpstream(event.target.checked)} />
                With their dependencies
              </label>
              <label
                className="check-field choose-option"
                title="Empty each table before it is loaded, so that it holds exactly what its input returns. A refresh by itself keeps rows that have left the input."
              >
                <input type="checkbox" checked={reload} onChange={(event) => setReload(event.target.checked)} />
                Reload
              </label>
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
                : `Refresh ${chosen.size} ${chosen.size === 1 ? 'transformation' : 'transformations'}`}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
