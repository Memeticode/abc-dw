import { skipToken, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { connectionKeys, getConnectionState, listConnections } from '../../api/connections'
import { createDataSource, dataSourceKeys, directoryText, listDataSources } from '../../api/dataSources'
import { directoryKeys, getDirectoryConnectionState, listDirectoryConnections } from '../../api/directories'
import { maxDescriptionLength } from '../../api/references'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { commentToSend } from '../referenceData/values'
import { sourceReading } from './registered'

interface NewDataSourceDialogProps {
  /** The connection the dialog starts with. Left out, it starts with this database. */
  connectionId?: string
  /** The database on that connection the dialog starts with. */
  database?: string
  /** True when the connection the dialog starts with is one to a directory. */
  isDirectory?: boolean
  /** The directory under that connection's own that the dialog starts with. */
  directory?: string
  onClose: () => void
  /** Called with the new source's ID once it has been created. */
  onCreated: (id: string) => void
}

/**
 * Asks what a new source reads and what it is called, and creates it. A source reads this
 * database, or one database on the server of a connection, or is one directory under the
 * directory of a connection to one. A database or a directory that is a source already is
 * shown as one and cannot be chosen.
 */
export function NewDataSourceDialog({
  connectionId,
  database,
  isDirectory = false,
  directory,
  onClose,
  onCreated,
}: NewDataSourceDialogProps) {
  const queryClient = useQueryClient()
  const formId = useId()
  const [id, setId] = useState('')
  const [description, setDescription] = useState('')
  const [chosenConnection, setChosenConnection] = useState(connectionId ?? '')
  const [chosenDatabase, setChosenDatabase] = useState(database ?? '')

  // A connection to a server and one to a directory never have the same ID, and which of the
  // two the chosen one is, is kept beside it.
  const [onDirectory, setOnDirectory] = useState(isDirectory)
  const [chosenDirectory, setChosenDirectory] = useState(directory ?? '')
  const linked = chosenConnection !== '' && !onDirectory

  const directoryConnections = useQuery({
    queryKey: directoryKeys.all,
    queryFn: listDirectoryConnections,
    retry: false,
  })

  // The directories to choose from are the ones the connection's directory holds right now.
  const directoryState = useQuery({
    queryKey: directoryKeys.state(chosenConnection),
    queryFn: onDirectory && chosenConnection !== '' ? () => getDirectoryConnectionState(chosenConnection) : skipToken,
    staleTime: 0,
  })

  const connections = useQuery({ queryKey: connectionKeys.all, queryFn: listConnections })

  // The databases to choose from are the ones the connection's server lists right now.
  const state = useQuery({
    queryKey: connectionKeys.state(chosenConnection),
    queryFn: linked ? () => getConnectionState(chosenConnection) : skipToken,
    staleTime: 0,
  })
  const databases = state.data?.reached ? state.data.databases : null

  // A database is a source once, whichever connection reaches it.
  const sources = useQuery({ queryKey: dataSourceKeys.all, queryFn: listDataSources })
  const connection = connections.data?.find((each) => each.id === chosenConnection)
  const reading = (name: string) =>
    connection && sourceReading(connection, name, sources.data ?? [], connections.data ?? [])
  const registered = linked ? reading(chosenDatabase.trim()) : undefined

  // A directory is a source once too, whatever capitals its name is written in.
  const wantedDirectory = chosenDirectory.trim().replace(/^\/+|\/+$/g, '')
  const registeredDirectory = onDirectory
    ? (sources.data ?? []).find(
        (source) =>
          source.type === 'Directory' &&
          source.connectionId === chosenConnection &&
          (source.directory ?? '').toLowerCase() === wantedDirectory.toLowerCase(),
      )
    : undefined

  const create = useMutation({
    mutationFn: () =>
      createDataSource({
        id: id.trim(),
        ...(linked ? { connectionId: chosenConnection, database: chosenDatabase.trim() } : {}),
        ...(onDirectory ? { connectionId: chosenConnection, directory: wantedDirectory } : {}),
        description: commentToSend(description),
      }),
    onSuccess: async (source) => {
      // A source of this ID that was read before it was deleted is not this one.
      void queryClient.resetQueries({ queryKey: dataSourceKeys.source(source.id) })
      await queryClient.invalidateQueries({ queryKey: dataSourceKeys.all, exact: true })
      onCreated(source.id)
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    create.mutate()
  }

  const incomplete =
    id.trim() === '' ||
    (linked && chosenDatabase.trim() === '') ||
    registered !== undefined ||
    registeredDirectory !== undefined

  return (
    <Dialog title="New source" onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body">
          <p>
            A source holds datasets, each made from one table or view, or from the files of a directory. Creating
            one only records it: its schema is created with its first dataset.
          </p>

          <div className="field">
            <label htmlFor={`${formId}-connection`}>Reads from</label>
            <select
              id={`${formId}-connection`}
              value={chosenConnection === '' ? '' : `${onDirectory ? 'directory' : 'server'}:${chosenConnection}`}
              onChange={(event) => {
                const [kind, ...rest] = event.target.value.split(':')
                setChosenConnection(rest.join(':'))
                setOnDirectory(kind === 'directory')
                setChosenDatabase('')
                setChosenDirectory('')
              }}
            >
              <option value="">This database</option>
              {(connections.data ?? []).map((connection) => (
                <option key={connection.id} value={`server:${connection.id}`}>
                  Connection {connection.id} ({connection.server})
                </option>
              ))}
              {(directoryConnections.data ?? []).map((connection) => (
                <option key={connection.id} value={`directory:${connection.id}`}>
                  Directory {connection.id} ({connection.path})
                </option>
              ))}
            </select>
            <p className="field-hint">
              {onDirectory
                ? 'The files of one directory, whose rows are copied into tables the warehouse keeps when a dataset is loaded.'
                : linked
                  ? 'The tables and views of one database on that server, read where they are.'
                  : 'The tables and views that are already in the database AbcDw runs on.'}
            </p>
            {connections.isError && <ErrorNote error={connections.error} onRetry={() => connections.refetch()} />}
          </div>

          {linked && (
            <div className="field">
              <label htmlFor={`${formId}-database`}>Database</label>
              {databases ? (
                <select
                  id={`${formId}-database`}
                  className="mono"
                  value={chosenDatabase}
                  onChange={(event) => setChosenDatabase(event.target.value)}
                >
                  <option value="">Choose a database</option>
                  {/* A database that was given and is no longer listed stays, so it is not lost silently. */}
                  {(databases.includes(chosenDatabase) || chosenDatabase === ''
                    ? databases
                    : [chosenDatabase, ...databases]
                  ).map((name) => {
                    const source = reading(name)
                    return (
                      <option key={name} value={name} disabled={source !== undefined}>
                        {source ? `${name} (already source ${source.id})` : name}
                      </option>
                    )
                  })}
                </select>
              ) : (
                <input
                  id={`${formId}-database`}
                  type="text"
                  className="mono"
                  value={chosenDatabase}
                  autoComplete="off"
                  spellCheck={false}
                  disabled={state.isPending}
                  placeholder={state.isPending ? 'Asking the server for its databases…' : undefined}
                  onChange={(event) => setChosenDatabase(event.target.value)}
                />
              )}
              {registered && (
                <div className="note warning" role="alert">
                  <p>
                    <span className="mono">{chosenDatabase.trim()}</span> is already registered as source{' '}
                    <Link
                      className="mono"
                      to={`/data-sources/sources/${encodeURIComponent(registered.id)}`}
                      onClick={onClose}
                    >
                      {registered.id}
                    </Link>
                    . A database can be a source once.
                  </p>
                </div>
              )}
              {state.data && !state.data.reached && (
                <p className="field-hint">
                  The server was not reached, so its databases cannot be listed. {state.data.error} You can
                  type the name of the database and create the source all the same.
                </p>
              )}
              {state.isError && <ErrorNote error={state.error} onRetry={() => state.refetch()} />}
              {databases && (
                <p className="field-hint">
                  The source gets a link of its own to this database, with the login and password of the
                  connection. Nothing is typed again.
                </p>
              )}
            </div>
          )}

          {onDirectory && (
            <div className="field">
              <label htmlFor={`${formId}-directory`}>
                <span>Directory</span>
                <span className="field-kind">Empty for the connection's own</span>
              </label>
              <input
                id={`${formId}-directory`}
                type="text"
                className="mono"
                value={chosenDirectory}
                autoComplete="off"
                spellCheck={false}
                list={`${formId}-directories`}
                placeholder="exports, or exports/2026"
                aria-describedby={`${formId}-directory-hint`}
                onChange={(event) => setChosenDirectory(event.target.value)}
              />
              <datalist id={`${formId}-directories`}>
                {(directoryState.data?.directories ?? []).map((name) => (
                  <option key={name} value={name} />
                ))}
              </datalist>
              {registeredDirectory && (
                <div className="note warning" role="alert">
                  <p>
                    <span className="mono">{directoryText(wantedDirectory)}</span> is already registered as source{' '}
                    <Link
                      className="mono"
                      to={`/data-sources/sources/${encodeURIComponent(registeredDirectory.id)}`}
                      onClick={onClose}
                    >
                      {registeredDirectory.id}
                    </Link>
                    . A directory can be a source once.
                  </p>
                </div>
              )}
              <p className="field-hint" id={`${formId}-directory-hint`}>
                Where the files are from the connection's directory, as the names of the directories on the way with
                a / between them. Only the files in that directory itself are its files, not those in directories
                under it.
                {directoryState.data && !directoryState.data.reached && (
                  <> The connection's directory was not read, so the directories in it cannot be offered.</>
                )}
              </p>
            </div>
          )}

          <div className="field">
            <label htmlFor={`${formId}-id`}>ID</label>
            <input
              id={`${formId}-id`}
              type="text"
              className="mono"
              value={id}
              autoFocus
              autoComplete="off"
              spellCheck={false}
              aria-describedby={`${formId}-id-hint`}
              onChange={(event) => setId(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-id-hint`}>
              Lower-case letters, digits, and underscores, up to 56 characters. Transformations read its
              datasets from the schema <span className="mono">source_{id.trim() === '' ? 'ID' : id.trim()}</span>,
              so the ID cannot be changed later.
            </p>
          </div>

          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-description`}
              rows={2}
              maxLength={maxDescriptionLength}
              placeholder="What the source is and what it holds."
              aria-describedby={`${formId}-description-hint`}
              value={description}
              onChange={(event) => setDescription(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-description-hint`}>
              Kept in AbcDw, with every revision of it, and can be changed later.
            </p>
          </div>

          {create.isError && <ErrorNote error={create.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={create.isPending || incomplete}>
            {create.isPending ? 'Creating…' : 'Create source'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
