import { useState } from 'react'
import type { GraphLayout } from './DependencyGraph'

/** Where the browser keeps which way a graph was last laid out, so graphs are laid out that way the next time. */
const layoutKey = 'abcdw.transformation-graph.layout'

/** The layout the browser remembers, or across when it remembers none or may not be asked. */
function rememberedLayout(): GraphLayout {
  try {
    return window.localStorage.getItem(layoutKey) === 'vertical' ? 'vertical' : 'horizontal'
  } catch {
    return 'horizontal'
  }
}

/**
 * Which way graphs are laid out, and the way to choose. The choice is one for every graph of
 * the feature, and the browser remembers it.
 */
export function useGraphLayout(): [GraphLayout, (chosen: GraphLayout) => void] {
  const [layout, setLayout] = useState<GraphLayout>(rememberedLayout)
  const choose = (chosen: GraphLayout) => {
    setLayout(chosen)
    try {
      window.localStorage.setItem(layoutKey, chosen)
    } catch {
      // A browser that keeps nothing still lays the graph out as asked, until the page is left.
    }
  }
  return [layout, choose]
}
