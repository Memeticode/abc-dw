import { useState } from 'react'

/** Where the browser keeps which boxes of the graph show their fields. */
const key = 'abcdw.semantic-graph.fields'

function remembered(): Set<string> {
  try {
    const kept: unknown = JSON.parse(window.localStorage.getItem(key) ?? '[]')
    return new Set(Array.isArray(kept) ? kept.filter((each) => typeof each === 'string') : [])
  } catch {
    return new Set()
  }
}

/**
 * The populations whose boxes in the graph show their fields, by their plural IDs, and the
 * way to say which do. The browser remembers it, so the graph comes back as it was left.
 */
export function useOpenBoxes(): [ReadonlySet<string>, (open: ReadonlySet<string>) => void] {
  const [open, setOpen] = useState<ReadonlySet<string>>(remembered)
  const choose = (chosen: ReadonlySet<string>) => {
    setOpen(chosen)
    try {
      window.localStorage.setItem(key, JSON.stringify([...chosen]))
    } catch {
      // A browser that keeps nothing still shows the boxes as asked, until the page is left.
    }
  }
  return [open, choose]
}
