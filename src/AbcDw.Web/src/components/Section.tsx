import type { ReactNode } from 'react'

/**
 * A part of a view under a heading that folds it away and brings it back. It starts open,
 * and is open again whenever the view is opened anew.
 */
export function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <details className="section" open>
      <summary>
        <h3>{title}</h3>
      </summary>
      <div className="section-body">{children}</div>
    </details>
  )
}
