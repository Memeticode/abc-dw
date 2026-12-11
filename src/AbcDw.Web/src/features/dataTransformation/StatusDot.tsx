import type { DotTone } from './standings'

/**
 * How something stands, as a dot in the colour its badge has elsewhere. What it stands for is
 * said when it is pointed at, and is what those who cannot see it are told.
 */
export function StatusDot({ tone, label }: { tone: DotTone; label: string }) {
  return <span className={`status-dot ${tone}`} title={label} role="img" aria-label={label} />
}
