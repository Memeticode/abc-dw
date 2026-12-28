import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { setTransformationTags, transformationKeys, type Transformation } from '../../api/transformations'
import { transformationTagKeys } from '../../api/transformationTags'
import { Dialog } from '../../components/Dialog'
import { ErrorNote } from '../../components/Feedback'
import { PencilIcon } from '../../components/icons'
import { TagChip } from './TagChip'
import { TagPicker } from './TagPicker'

/**
 * The tags a transformation is marked with, as they are shown, with the way to change them at
 * the far right. Changing them leaves its definition as it is, at the revision it is at, and
 * is kept in its history.
 */
export function TransformationTags({ transformation }: { transformation: Transformation }) {
  const [editing, setEditing] = useState(false)

  return (
    <div className="tags-row">
      {transformation.tags.length === 0 ? (
        <span className="muted">None</span>
      ) : (
        <ul className="tag-list" aria-label="Tags">
          {transformation.tags.map((tag) => (
            <li key={tag.id}>
              <TagChip name={tag.name} color={tag.color} title={tag.description ?? undefined} />
            </li>
          ))}
        </ul>
      )}
      <button
        type="button"
        className="icon-button for-change"
        aria-label="Change the tags"
        title="Change the tags"
        onClick={() => setEditing(true)}
      >
        <PencilIcon />
      </button>
      {editing && <TagsDialog transformation={transformation} onClose={() => setEditing(false)} />}
    </div>
  )
}

/** The tags there are, to tick the ones the transformation is to be marked with, and why. */
function TagsDialog({ transformation, onClose }: { transformation: Transformation; onClose: () => void }) {
  const queryClient = useQueryClient()
  const formId = useId()
  const had = transformation.tags.map((tag) => tag.id)
  const [tagIds, setTagIds] = useState<number[]>(had)
  const [why, setWhy] = useState('')
  const differs = tagIds.length !== had.length || tagIds.some((id) => !had.includes(id))

  const save = useMutation({
    mutationFn: () => setTransformationTags(transformation.id, tagIds, why),
    onSuccess: () => {
      // The list shows and filters by the tags, and each tag says how many transformations it marks.
      void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
      void queryClient.invalidateQueries({ queryKey: transformationTagKeys.all })
      onClose()
    },
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (differs && !save.isPending) {
      save.mutate()
    }
  }

  return (
    <Dialog title={`Tags of ${transformation.id}`} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit}>
        <div className="dialog-body">
          <div className="field">
            <span className="field-label" id={`${formId}-tags`}>
              Tags
            </span>
            <TagPicker labelledBy={`${formId}-tags`} values={tagIds} onChange={setTagIds} />
            <p className="field-hint">
              The definition stays as it is, at revision {transformation.revision}. What was given and taken is kept
              in the history.
            </p>
          </div>
          <div className="field comment-field">
            <label htmlFor={`${formId}-why`}>
              <span>Why</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-why`}
              rows={2}
              maxLength={2000}
              placeholder="Why the tags are changed. It is kept in the history of the definition."
              value={why}
              onChange={(event) => setWhy(event.target.value)}
            />
          </div>
          {save.isError && <ErrorNote error={save.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!differs || save.isPending}>
            {save.isPending ? 'Saving…' : 'Save'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
