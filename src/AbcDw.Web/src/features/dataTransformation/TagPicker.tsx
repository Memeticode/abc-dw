import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router'
import { listTransformationTags, transformationTagKeys } from '../../api/transformationTags'
import { ErrorNote, Loading } from '../../components/Feedback'
import { TagChip } from './TagChip'

interface TagPickerProps {
  /** The id of the element that names the choice, such as the label of its field. */
  labelledBy: string
  /** The numbers of the tags that are chosen. */
  values: readonly number[]
  onChange: (values: number[]) => void
}

/**
 * The tags there are, each as it is shown, with a box to tick for the ones a transformation
 * is to be marked with. The tags are defined under Metadata, which it points to, and says so
 * alone while there are none.
 */
export function TagPicker({ labelledBy, values, onChange }: TagPickerProps) {
  const tags = useQuery({ queryKey: transformationTagKeys.all, queryFn: listTransformationTags })

  if (tags.isPending) {
    return <Loading label="Loading the tags…" />
  }

  if (tags.isError) {
    return <ErrorNote error={tags.error} onRetry={() => tags.refetch()} />
  }

  if (tags.data.length === 0) {
    return (
      <p className="muted">
        There are no tags yet. They are defined under <Link to="/data-transformation/metadata">Metadata</Link>.
      </p>
    )
  }

  const toggle = (id: number, chosen: boolean) =>
    // Kept in the order the tags are listed in, which is by name, whatever order they were ticked in.
    onChange(tags.data.filter((tag) => (tag.id === id ? chosen : values.includes(tag.id))).map((tag) => tag.id))

  return (
    <div className="tag-picker" role="group" aria-labelledby={labelledBy}>
      {tags.data.map((tag) => (
        <label key={tag.id} className="tag-choice" title={tag.description ?? undefined}>
          <input
            type="checkbox"
            aria-label={tag.name}
            checked={values.includes(tag.id)}
            onChange={(event) => toggle(tag.id, event.target.checked)}
          />
          <TagChip name={tag.name} color={tag.color} />
        </label>
      ))}
    </div>
  )
}
