import type { ReactNode } from 'react'

/**
 * A part of a view under a heading that folds it away and brings it back. It starts open,
 * and is open again whenever the view is opened anew. What is given as `actions`, such as a
 * button to add something, stands beside the heading and is there while the part is folded.
 * A part that stands under a heading of its own, with other parts, says so with `sub`.
 */
export function Section({
  title,
  actions,
  sub = false,
  children,
}: {
  title: string
  actions?: ReactNode
  sub?: boolean
  children: ReactNode
}) {
  return (
    <details className="section" open>
      <summary>
        {sub ? <h4>{title}</h4> : <h3>{title}</h3>}
        {actions && (
          // A click on an action is the action's own, and does not fold the part as well.
          <span className="section-actions" onClick={(event) => event.preventDefault()}>
            {actions}
          </span>
        )}
      </summary>
      <div className="section-body">{children}</div>
    </details>
  )
}
