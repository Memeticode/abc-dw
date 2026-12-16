import type { GraphLayout } from '../../components/layeredLayout'

const layouts: { id: GraphLayout; label: string; title: string }[] = [
  { id: 'horizontal', label: 'Horizontal', title: 'What something reads stands to its left' },
  { id: 'vertical', label: 'Vertical', title: 'What something reads stands above it' },
]

/**
 * The two ways a graph can be laid out, as buttons side by side with the one in use pressed in.
 * What pointing at each says is about the graph of the transformations, unless `titles` says
 * what it is about another graph.
 */
export function GraphLayoutChoice({
  layout,
  onChoose,
  titles,
}: {
  layout: GraphLayout
  onChoose: (chosen: GraphLayout) => void
  titles?: Record<GraphLayout, string>
}) {
  return (
    <div className="choice" role="group" aria-label="Layout of the graph">
      {layouts.map((each) => (
        <button
          key={each.id}
          type="button"
          title={titles?.[each.id] ?? each.title}
          aria-pressed={layout === each.id}
          onClick={() => onChoose(each.id)}
        >
          {each.label}
        </button>
      ))}
    </div>
  )
}
