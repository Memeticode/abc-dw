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
 * What the deployment's database can connect to: for each kind of connection, whether
 * connections of that kind can be made, and why not when they cannot. What a kind needs,
 * such as an extension, is installed from here and nowhere else, and only when asked for.
 */
export function ConnectionKindsCard() {
  const queryClient = useQueryClient()
  const [enabling, setEnabling] = useState<ConnectionKind | null>(null)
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
                {kind.reason ?? 'Connections of this kind can be made on the Data Sources page.'}
              </span>
              <span className="kind-state">
                {kind.availability === 'Available' ? (
                  <span className="badge ok">Available</span>
                ) : kind.availability === 'CanBeEnabled' ? (
                  <>
                    <span className="badge warn">Not enabled</span>
                    <button type="button" className="button primary small" onClick={() => setEnabling(kind.kind)}>
                      <PlusIcon />
                      Enable
                    </button>
                  </>
                ) : (
                  <span className="badge">Not available</span>
                )}
              </span>
            </li>
          ))}
        </ul>
      )}

      {enabling && (
        <ConfirmChangeDialog
          title={`Enable connections to a ${kindLabels[enabling]}`}
          confirmLabel="Enable"
          preview={() => previewEnableConnectionKind(enabling)}
          apply={() => enableConnectionKind(enabling)}
          onClose={() => setEnabling(null)}
          onDone={() => {
            setEnabling(null)
            void queryClient.invalidateQueries({ queryKey: connectionKeys.kinds })
          }}
        >
          <p>
            This installs in the database what a connection to a {kindLabels[enabling]} needs. It makes no
            connection: those are made on the Data Sources page.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
