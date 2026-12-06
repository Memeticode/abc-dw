/** The header at the top of a feature's page: the name of the feature, and what it is for. */
export function FeatureHeader({ title, summary }: { title: string; summary: string }) {
  return (
    <header className="feature-header">
      <h1>{title}</h1>
      <p className="muted">{summary}</p>
    </header>
  )
}
