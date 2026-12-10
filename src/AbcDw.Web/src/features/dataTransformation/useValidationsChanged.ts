import { useQueryClient } from '@tanstack/react-query'
import { transformationKeys } from '../../api/transformations'

/**
 * What to call once a validation of a transformation was added, changed, removed, or checked:
 * everything that is known of the transformation is out of date then, its validations with
 * it, and so is what the list of transformations says of it.
 */
export function useValidationsChanged(transformationId: string): () => void {
  const queryClient = useQueryClient()
  return () => {
    void queryClient.invalidateQueries({ queryKey: transformationKeys.one(transformationId) })
    void queryClient.invalidateQueries({ queryKey: transformationKeys.all, exact: true })
  }
}
