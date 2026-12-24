import { useState } from 'react'
import type { GraphLayout } from './layeredLayout'

/** The graphs whose layout the browser remembers, each by the name its choice is kept under. */
export type RememberedGraph = 'transformation-graph' | 'source-diagram' | 'semantic-graph'

/** Where the browser keeps which way the graphs of one kind were last laid out. */
const keyOf = (of: RememberedGraph) => `abcdw.${of}.layout`

/** The layout the browser remembers, or the usual one when it remembers none or may not be asked. */
function rememberedLayout(of: RememberedGraph, usual: GraphLayout): GraphLayout {
  try {
    const kept = window.localStorage.getItem(keyOf(of))
    return kept === 'horizontal' || kept === 'vertical' ? kept : usual
  } catch {
    return usual
  }
}

/**
 * Which way the graphs of one kind are laid out, and the way to choose. The choice is one for
 * every graph of that kind, and the browser remembers it, so graphs are laid out that way the
 * next time. Until a choice is made they are laid out the usual way, which is across unless
 * told otherwise.
 */
export function useGraphLayout(
  of: RememberedGraph,
  usual: GraphLayout = 'horizontal',
): [GraphLayout, (chosen: GraphLayout) => void] {
  const [layout, setLayout] = useState<GraphLayout>(() => rememberedLayout(of, usual))
  const choose = (chosen: GraphLayout) => {
    setLayout(chosen)
    try {
      window.localStorage.setItem(keyOf(of), chosen)
    } catch {
      // A browser that keeps nothing still lays the graph out as asked, until the page is left.
    }
  }
  return [layout, choose]
}
