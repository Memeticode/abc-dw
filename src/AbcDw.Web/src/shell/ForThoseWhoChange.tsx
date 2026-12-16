import type { ReactNode } from 'react'
import { EmptyState } from '../components/Feedback'
import { useAllowed } from './session'

/**
 * Shows a page that is for changing what the warehouse holds to those who may, and says so
 * to anyone else who comes to its address. The API refuses them either way: this spares them
 * filling in a form that would be refused.
 */
export function ForThoseWhoChange({ children }: { children: ReactNode }) {
  const allowed = useAllowed()
  return allowed.change ? (
    children
  ) : (
    <EmptyState title="This is not for your role">
      Changing what the warehouse holds takes the role Engineer. An administrator can give you another role.
    </EmptyState>
  )
}
