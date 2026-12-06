import { FeatureHeader } from './FeatureHeader'

interface PlannedPart {
  title: string
  /** What the part is for. */
  description: string
}

/**
 * The page of a feature that is not built yet: what the feature is for, and the parts planned
 * for it. A feature stops using this once it has a page of its own.
 */
export function PlannedFeature({ title, summary, parts }: { title: string; summary: string; parts: PlannedPart[] }) {
  return (
    <div className="feature">
      <FeatureHeader title={title} summary={summary} />
      <div className="planned-body">
        <p>This feature is not built yet. These are the parts planned for it.</p>
        <ul className="planned-parts">
          {parts.map((part) => (
            <li key={part.title} className="panel">
              <h2>{part.title}</h2>
              <p className="muted">{part.description}</p>
            </li>
          ))}
        </ul>
      </div>
    </div>
  )
}
