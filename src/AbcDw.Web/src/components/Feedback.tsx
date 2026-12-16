import type { ReactNode } from 'react'
import { Link } from 'react-router'
import { errorText, isNotSetUp } from '../api/client'

/** Says that something is being read. */
export function Loading({ label = 'Loading…' }: { label?: string }) {
  return (
    <p className="loading" role="status">
      {label}
    </p>
  )
}

/**
 * Shows what went wrong, with a way to try again when there is one. An error that says the
 * database is not set up comes with the way to the page where that is done.
 */
export function ErrorNote({ error, onRetry }: { error: unknown; onRetry?: () => void }) {
  return (
    <div className="note error" role="alert">
      <p>{errorText(error)}</p>
      {isNotSetUp(error) && <Link to="/administration/engine">Go to Administration</Link>}
      {onRetry && (
        <button type="button" className="button small" onClick={onRetry}>
          Try again
        </button>
      )}
    </div>
  )
}

/** Fills a place that has nothing to show yet, and says what to do about it. */
export function EmptyState({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <div className="empty-state">
      <h2>{title}</h2>
      {children && <div className="empty-state-body">{children}</div>}
    </div>
  )
}
