import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  dataSourceKeys,
  listDataSources,
  listRelations,
  previewRegisterDatasets,
  registerDatasets,
  relationText,
  type DataSourceSummary,
  type Relation,
  type RelationKind,
} from '../../api/dataSources'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { datasetsByRelation } from './registered'

/**
 * The ID a dataset gets when its table or view is registered without one being chosen: its
 * name in lower case, when that can be an ID. The server decides; this keeps the form from
 * offering what it would refuse.
 */
function defaultId(relation: Relation): string | null {
  const id = relation.name.toLowerCase()
  return /^[a-z_][a-z0-9_]*$/.test(id) && id.length <= 63 ? id : null
}

const kindLabels: Record<RelationKind, string> = {
  Table: 'table',
  View: 'view',
  MaterializedView: 'materialized view',
  ForeignTable: 'foreign table',
  Synonym: 'synonym',
}

/** The relations of each schema, in the order the server lists them. */
function bySchema(relations: Relation[]): [string, Relation[]][] {
  const groups = new Map<string, Relation[]>()
  for (const relation of relations) {
    groups.set(relation.schema, [...(groups.get(relation.schema) ?? []), relation])
  }

  return [...groups]
}

interface RegisterManyDialogProps {
  source: DataSourceSummary
  onClose: () => void
}

/**
 * Registers several tables and views of a source at once. Each becomes a dataset with its
 * name in lower case as its ID and every column that can be part of one. What was ticked is
 * shown as the change it would make before it is made, and all of it is made or none.
 */
export function RegisterManyDialog({ source, onClose }: RegisterManyDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [ticked, setTicked] = useState<Set<string>>(new Set())
  const [reviewing, setReviewing] = useState<Relation[] | null>(null)

  // What is in the database can change without AbcDw knowing, so it is asked for each time.
  const relations = useQuery({
    queryKey: dataSourceKeys.relations(source.id),
    queryFn: () => listRelations(source.id),
    staleTime: 0,
  })

  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const registered = datasetsByRelation(source, sources.data ?? [])
  const taken = new Set(source.datasets.map((dataset) => dataset.id))
  const unregistered = (relations.data ?? []).filter((relation) => !registered.has(relationText(relation)))

  /** Why a table or view cannot be registered here, or null when it can. */
  const refusal = (relation: Relation) => {
    const id = defaultId(relation)
    return id === null
      ? 'Its name cannot be an ID. Register it on its own.'
      : taken.has(id)
        ? `The ID ${id} is taken. Register it on its own.`
        : null
  }

  const offered = unregistered.filter((relation) => refusal(relation) === null)
  const chosen = offered.filter((relation) => ticked.has(relationText(relation)))

  // Two tables of the same name in different schemas would get the same ID.
  const ids = chosen.map((relation) => defaultId(relation))
  const repeated = [...new Set(ids.filter((id, index) => ids.indexOf(id) !== index))]

  const tick = (which: Relation[], on: boolean) =>
    setTicked((current) => {
      const next = new Set(current)
      for (const relation of which) {
        if (on) next.add(relationText(relation))
        else next.delete(relationText(relation))
      }

      return next
    })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (chosen.length > 0 && repeated.length === 0) {
      setReviewing(chosen)
    }
  }

  return (
    <>
      <Dialog title={`Register tables and views of ${source.id}`} onClose={onClose} wide>
        <form className="dialog-form" onSubmit={submit} noValidate>
          <div className="dialog-body">
            <p>
              Each one ticked becomes a dataset of <span className="mono">{source.id}</span>, with its name in
              lower case as its ID and every column that can be part of a dataset. No rows are copied. To
              choose the ID or the columns of one, register it on its own.
            </p>

            {relations.isPending && <Loading label="Looking for tables and views…" />}
            {relations.isError && <ErrorNote error={relations.error} onRetry={() => relations.refetch()} />}
            {relations.data && unregistered.length === 0 && (
              <div className="note">
                <p>Every table and view is registered already.</p>
              </div>
            )}

            {unregistered.length > 0 && (
              <fieldset className="column-choices">
                <legend>Tables and views that are not registered</legend>
                <table>
                  <thead>
                    <tr>
                      <th scope="col">
                        <input
                          type="checkbox"
                          aria-label="Every table and view"
                          title="Every table and view"
                          checked={offered.length > 0 && chosen.length === offered.length}
                          disabled={offered.length === 0}
                          onChange={(event) => tick(offered, event.target.checked)}
                        />
                      </th>
                      <th scope="col">Table or view</th>
                      <th scope="col">Kind</th>
                      <th scope="col">Dataset it becomes</th>
                    </tr>
                  </thead>
                  {bySchema(unregistered).map(([schema, inSchema]) => {
                    const offeredHere = inSchema.filter((relation) => refusal(relation) === null)
                    const chosenHere = offeredHere.filter((relation) => ticked.has(relationText(relation)))
                    return (
                      <tbody key={schema}>
                        <tr className="group">
                          <td>
                            <input
                              type="checkbox"
                              id={`${formId}-${schema}`}
                              aria-label={`Everything in the schema ${schema}`}
                              checked={offeredHere.length > 0 && chosenHere.length === offeredHere.length}
                              disabled={offeredHere.length === 0}
                              onChange={(event) => tick(offeredHere, event.target.checked)}
                            />
                          </td>
                          <th scope="rowgroup" colSpan={3}>
                            <label htmlFor={`${formId}-${schema}`} className="mono">
                              {schema}
                            </label>
                          </th>
                        </tr>
                        {inSchema.map((relation) => {
                          const why = refusal(relation)
                          return (
                            <tr key={relation.name}>
                              <td>
                                <input
                                  type="checkbox"
                                  aria-label={
                                    why === null
                                      ? `Register ${relationText(relation)}`
                                      : `${relationText(relation)} cannot be registered here`
                                  }
                                  checked={why === null && ticked.has(relationText(relation))}
                                  disabled={why !== null}
                                  onChange={(event) => tick([relation], event.target.checked)}
                                />
                              </td>
                              <td className="mono">{relation.name}</td>
                              <td className="muted">{kindLabels[relation.kind]}</td>
                              {why === null ? (
                                <td className="mono">
                                  {source.schema}.{defaultId(relation)}
                                </td>
                              ) : (
                                <td className="muted">{why}</td>
                              )}
                            </tr>
                          )
                        })}
                      </tbody>
                    )
                  })}
                </table>
              </fieldset>
            )}

            {repeated.length > 0 && (
              <div className="note warning" role="alert">
                <p>
                  More than one of the ticked tables would get the ID{' '}
                  <span className="mono">{repeated.join(', ')}</span>. Untick all but one, and register the
                  others on their own.
                </p>
              </div>
            )}
          </div>

          <footer className="dialog-footer">
            <button type="button" className="button" onClick={onClose}>
              Cancel
            </button>
            <button type="submit" className="button primary" disabled={chosen.length === 0 || repeated.length > 0}>
              Review{chosen.length > 0 ? ` ${chosen.length}` : ''}
            </button>
          </footer>
        </form>
      </Dialog>

      {reviewing && (
        <ConfirmChangeDialog
          title={`Register ${reviewing.length} ${reviewing.length === 1 ? 'dataset' : 'datasets'} of ${source.id}`}
          confirmLabel={reviewing.length === 1 ? 'Register dataset' : 'Register datasets'}
          preview={() => previewRegisterDatasets(source.id, reviewing)}
          apply={() => registerDatasets(source.id, reviewing)}
          onClose={() => setReviewing(null)}
          onDone={() => {
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.source(source.id) })
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
            onClose()
          }}
        >
          <p>
            {reviewing.length === 1 ? 'One dataset is' : `${reviewing.length} datasets are`} recorded, each
            with a view in <span className="mono">{source.schema}</span>
            {source.connectionId !== null && ' over a linked table that reads the other server'}. No rows are
            copied, and nothing is changed where the rows are. Either all of them are registered or none is.
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
