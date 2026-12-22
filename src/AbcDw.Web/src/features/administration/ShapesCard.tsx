import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { administrationKeys, enableShapes, getShapeSupport, previewEnableShapes } from '../../api/administration'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon } from '../../components/icons'

/**
 * Whether the deployment's database can hold shapes, columns of the kinds Geography and
 * Geometry, and why not when it cannot. What that needs of the database, such as an
 * extension, is installed from here and nowhere else, and only when asked for.
 */
export function ShapesCard() {
  const queryClient = useQueryClient()
  const [installing, setInstalling] = useState(false)
  const support = useQuery({ queryKey: administrationKeys.shapes, queryFn: getShapeSupport })

  return (
    <div className="panel database-card">
      {support.isPending && <Loading label="Asking the database…" />}
      {support.isError && <ErrorNote error={support.error} onRetry={() => support.refetch()} />}
      {support.data && (
        <ul className="schemas kinds">
          <li>
            <span>Shapes</span>
            <span className="muted">
              {support.data.reason ??
                'Columns of the kinds Geography and Geometry can be held: points, lines, and areas on the earth or on a flat plane.'}
            </span>
            <span className="kind-state">
              {support.data.availability === 'Available' ? (
                <span className="badge ok">Available</span>
              ) : support.data.availability === 'CanBeEnabled' ? (
                <>
                  <span className="badge warn">Not enabled</span>
                  <button type="button" className="button primary small for-administrator" onClick={() => setInstalling(true)}>
                    <PlusIcon />
                    Enable
                  </button>
                </>
              ) : (
                <span className="badge">Not available</span>
              )}
            </span>
          </li>
        </ul>
      )}

      {installing && (
        <ConfirmChangeDialog
          title="Enable shapes"
          confirmLabel="Enable"
          preview={previewEnableShapes}
          apply={enableShapes}
          onClose={() => setInstalling(false)}
          onDone={() => {
            setInstalling(false)
            void queryClient.invalidateQueries({ queryKey: administrationKeys.shapes })
          }}
        >
          <p>
            This installs in the database what columns of shapes need. It changes no table: a column of shapes is
            made where a dataset, a transformation, or a reference is given one.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
