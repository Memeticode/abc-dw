import type { TagColor } from '../../api/transformationTags'

/**
 * A tag as it is shown wherever it stands: its name, with a dot of its colour before it and a
 * wash of that colour behind it. The name is written in the colour of all writing, so that it
 * reads the same in every colour, and a tag without a colour is a plain one.
 */
export function TagChip({ name, color, title }: { name: string; color: TagColor | null; title?: string }) {
  return (
    <span className={color === null ? 'tag-chip' : `tag-chip colored tag-${color.toLowerCase()}`} title={title}>
      {name}
    </span>
  )
}
