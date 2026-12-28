import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  connectionKeys,
  enableConnectionKind,
  getConnectionKinds,
  kindLabels,
  previewEnableConnectionKind,
  type ConnectionKind,
} from '../../api/connections'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon } from '../../components/icons'

/**
 * What is to be installed for a kind: everything connections of the kind need, or, where
 * connections can be made already, the rest: what reading constraints and indexes needs.
 */
interface Installing {
  kind: ConnectionKind
  rest: boolean
}

/**
 * What the deployment's database can connect to: for each kind of connection, whether
 * connections of that kind can be made, and why not when they cannot. Where they can, it
 * also says when the constraints and indexes of the tables they reach cannot be read yet.
 * What a kind needs, such as an extension, is installed from here and nowhere else, and
 * only when asked for.
 */
export function ConnectionKindsCard() {
  const queryClient = useQueryClient()
  const [installing, setInstalling] = useState<Installing | null>(null)
  const kinds = useQuery({ queryKey: connectionKeys.kinds, queryFn: getConnectionKinds })

  return (
    <div className="panel database-card">
      {kinds.isPending && <Loading label="Asking the database…" />}
      {kinds.isError && <ErrorNote error={kinds.error} onRetry={() => kinds.refetch()} />}
      {kinds.data && (
        <ul className="schemas kinds">
          {kinds.data.map((kind) => (
            <li key={kind.kind}>
              <span>{kindLabels[kind.kind]}</span>
              <span className="muted">
                {kind.reason ?? 'Connections of this kind can be made below.'}
              </span>
              <span className="kind-state">
                {kind.availability === 'Available' ? (
                  <span className="badge ok">Available</span>
                ) : kind.availability === 'CanBeEnabled' ? (
                  <>
                    <span className="badge warn">Not enabled</span>
                    <button
                      type="button"
                      className="button primary small for-administrator"
                      onClick={() => setInstalling({ kind: kind.kind, rest: false })}
                    >
                      <PlusIcon />
                      Enable
                    </button>
                  </>
                ) : (
                  <span className="badge">Not available</span>
                )}
              </span>

              {/* Where connections can be made and something more is missing, that has a line of its own. */}
              {kind.availability === 'Available' && kind.definitions !== 'Available' && (
                <>
                  <span />
                  <span className="muted">
                    The constraints and indexes of the tables on such a server cannot be read yet.{' '}
                    {kind.definitionsReason}
                  </span>
                  <span className="kind-state">
                    {kind.definitions === 'CanBeEnabled' ? (
                      <>
                        <span className="badge warn">Not installed</span>
                        <button
                          type="button"
                          className="button primary small for-administrator"
                          onClick={() => setInstalling({ kind: kind.kind, rest: true })}
                        >
                          <PlusIcon />
                          Install
                        </button>
                      </>
                    ) : (
                      <span className="badge">Not available</span>
                    )}
                  </span>
                </>
              )}
            </li>
          ))}
        </ul>
      )}

      {installing && (
        <ConfirmChangeDialog
          title={
            installing.rest
              ? `Install what is missing for a ${kindLabels[installing.kind]}`
              : `Enable connections to a ${kindLabels[installing.kind]}`
          }
          confirmLabel={installing.rest ? 'Install' : 'Enable'}
          preview={() => previewEnableConnectionKind(installing.kind)}
          apply={() => enableConnectionKind(installing.kind)}
          onClose={() => setInstalling(null)}
          onDone={() => {
            setInstalling(null)
            void queryClient.invalidateQueries({ queryKey: connectionKeys.kinds })
          }}
        >
          {installing.rest ? (
            <p>
              This installs in the database what reading the constraints and indexes of tables on a{' '}
              {kindLabels[installing.kind]} needs. The connections and sources that are there stay as they are.
            </p>
          ) : (
            <p>
              This installs in the database what a connection to a {kindLabels[installing.kind]} needs. It makes
              no connection: one is made after it, with New connection.
            </p>
          )}
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
