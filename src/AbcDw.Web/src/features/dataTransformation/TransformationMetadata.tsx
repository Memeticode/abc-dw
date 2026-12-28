import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { isNotSetUp } from '../../api/client'
import { maxDescriptionLength } from '../../api/references'
import {
  changeTransformationTag,
  createTransformationTag,
  deleteTransformationTag,
  listTransformationTags,
  maxTagNameLength,
  previewDeleteTransformationTag,
  tagColors,
  transformationTagKeys,
  type TagColor,
  type TransformationTag,
  type TransformationTagDraft,
} from '../../api/transformationTags'
import { transformationKeys } from '../../api/transformations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { DatabaseNotSetUp } from '../../shell/DatabaseNotSetUp'
import { useAllowed } from '../../shell/session'
import { formatMoment } from '../referenceData/values'
import { TagChip } from './TagChip'

/**
 * What transformations are described with besides their definitions, a part under a heading
 * for each kind of it. The first is the tags: the words users make up to mark transformations
 * with, which an engineer creates, changes, and deletes here.
 */
export function TransformationMetadata() {
  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>Metadata</h2>
          </div>
          <p className="muted">What transformations are described with, besides their definitions.</p>
        </div>
      </header>
      <div className="detail-body">
        <Tags />
      </div>
    </div>
  )
}

/**
 * The tags there are, each as it is shown, with what it means, how many transformations are
 * marked with it, and who saved it last. One is created and changed in a dialog, and deleted
 * once what that does was looked over, which says which transformations lose it.
 */
function Tags() {
  const queryClient = useQueryClient()
  const allowed = useAllowed()
  const [editing, setEditing] = useState<TransformationTag | 'new' | null>(null)
  const [deleting, setDeleting] = useState<TransformationTag | null>(null)
  const tags = useQuery({ queryKey: transformationTagKeys.all, queryFn: listTransformationTags })

  // A tag that was saved or deleted is read again with the others, since their order goes by their names.
  const refresh = () => void queryClient.invalidateQueries({ queryKey: transformationTagKeys.all })

  // A database that was set up before there were tags lacks their table, which setting it up again creates.
  if (isNotSetUp(tags.error)) {
    return <DatabaseNotSetUp error={tags.error} />
  }

  return (
    <div className="transformation-tags">
      {/* The dialogs stand outside the part that folds, so that New opens one while the part is folded. */}
      <Section
        title="Tags"
        actions={
          <button
            type="button"
            className="button small primary for-change"
            aria-label="New tag"
            disabled={!tags.isSuccess}
            onClick={() => setEditing('new')}
          >
            <PlusIcon />
            New
          </button>
        }
      >
        <p className="field-hint">
          A tag is a word to mark transformations with, such as bronze, silver, and gold for how far along the data of a
          table is. It says something to those who read it, and changes nothing about how a transformation is refreshed.
        </p>
        {tags.isPending ? (
          <Loading label="Loading the tags…" />
        ) : tags.isError ? (
          <ErrorNote error={tags.error} onRetry={() => tags.refetch()} />
        ) : tags.data.length === 0 ? (
          <p className="muted">There are no tags yet.</p>
        ) : (
          <div className="panel">
            <table className="grid plain definition tags">
              <thead>
                <tr>
                  <th scope="col"><span className="th-label">Tag</span></th>
                  <th scope="col"><span className="th-label">Description</span></th>
                  <th scope="col" className="num"><span className="th-label">Transformations</span></th>
                  <th scope="col"><span className="th-label">Last saved</span></th>
                  {allowed.change && (
                    <th scope="col" className="actions"><span className="visually-hidden">Actions</span></th>
                  )}
                </tr>
              </thead>
              <tbody>
                {tags.data.map((tag) => (
                  <tr key={tag.id}>
                    <td>
                      <TagChip name={tag.name} color={tag.color} />
                    </td>
                    <td className="wrap">
                      {tag.description === null ? (
                        <span className="muted">None</span>
                      ) : (
                        // What it means is shown with the line breaks it was written with.
                        <div className="described-text">{tag.description}</div>
                      )}
                    </td>
                    <td className="num" title="How many transformations are marked with it">
                      {tag.transformationCount}
                    </td>
                    <td className="muted">
                      {tag.changedAt === null ? '–' : formatMoment(tag.changedAt)}
                      {tag.changedBy !== null && <> by {tag.changedBy}</>}
                    </td>
                    {allowed.change && (
                      <td className="actions">
                        <button
                          type="button"
                          className="icon-button"
                          aria-label={`Change tag ${tag.name}`}
                          title="Change"
                          onClick={() => setEditing(tag)}
                        >
                          <PencilIcon />
                        </button>
                        <button
                          type="button"
                          className="icon-button danger"
                          aria-label={`Delete tag ${tag.name}`}
                          title="Delete"
                          onClick={() => setDeleting(tag)}
                        >
                          <TrashIcon />
                        </button>
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Section>

      {editing !== null && (
        <TagDialog
          existing={editing === 'new' ? undefined : editing}
          others={(tags.data ?? []).filter((tag) => editing === 'new' || tag.id !== editing.id)}
          onClose={() => setEditing(null)}
          onDone={() => {
            setEditing(null)
            refresh()
            // The transformations it marks say its name and show its colour.
            void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
          }}
        />
      )}

      {deleting && (
        <ConfirmChangeDialog
          title={`Delete tag ${deleting.name}`}
          confirmLabel="Delete tag"
          confirmWithWarningsLabel="Delete tag and take it from them"
          warningsTitle="Transformations are marked with this tag."
          warningsNote="Each of them gets an entry in its history that says the tag was taken from it."
          danger
          preview={() => previewDeleteTransformationTag(deleting.id)}
          apply={() => deleteTransformationTag(deleting.id)}
          onClose={() => setDeleting(null)}
          onDone={() => {
            setDeleting(null)
            refresh()
            // The transformations it marked no longer say it.
            void queryClient.invalidateQueries({ queryKey: transformationKeys.all })
          }}
        >
          <p>
            There is no tag <TagChip name={deleting.name} color={deleting.color} /> any more. A tag of the same name
            that is created later is another tag.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

interface TagDialogProps {
  /** The tag that is changed, or left out for one that is created. */
  existing?: TransformationTag
  /** The other tags, whose names this one cannot take. */
  others: TransformationTag[]
  onClose: () => void
  /** Called once the tag has been saved. */
  onDone: () => void
}

/**
 * The form for a tag: its name, what it means, and its colour, with the tag as it will look.
 * Nothing is kept until it is saved, and then all of it is: what was emptied is taken away.
 */
function TagDialog({ existing, others, onClose, onDone }: TagDialogProps) {
  const formId = useId()
  const [name, setName] = useState(existing?.name ?? '')
  const [description, setDescription] = useState(existing?.description ?? '')
  const [color, setColor] = useState<TagColor | null>(existing?.color ?? null)

  const draft: TransformationTagDraft = {
    name: name.trim(),
    description: description.trim() === '' ? null : description,
    color,
  }

  // Names that differ only in their capitals count as the same, which the server says too.
  const taken = others.find((tag) => tag.name.toLowerCase() === draft.name.toLowerCase())
  const differs =
    existing === undefined ||
    draft.name !== existing.name ||
    draft.description !== existing.description ||
    draft.color !== existing.color
  const canSave = draft.name !== '' && taken === undefined && differs

  const save = useMutation({
    mutationFn: () => (existing ? changeTransformationTag(existing.id, draft) : createTransformationTag(draft)),
    onSuccess: onDone,
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canSave && !save.isPending) {
      save.mutate()
    }
  }

  return (
    <Dialog title={existing ? `Change tag ${existing.name}` : 'New tag'} onClose={onClose}>
      <form className="dialog-form" onSubmit={submit} noValidate>
        <div className="dialog-body tag-form">
          <div className="field">
            <label htmlFor={`${formId}-name`}>Name</label>
            <input
              id={`${formId}-name`}
              type="text"
              value={name}
              maxLength={maxTagNameLength}
              placeholder="gold"
              autoComplete="off"
              autoFocus
              aria-invalid={taken !== undefined}
              aria-describedby={`${formId}-name-hint`}
              onChange={(event) => setName(event.target.value)}
            />
            {taken === undefined ? (
              <p className="field-hint" id={`${formId}-name-hint`}>
                A word or two. It can be changed later, and the tag stays on what it marks.
              </p>
            ) : (
              <p className="field-error" id={`${formId}-name-hint`} role="alert">
                There is a tag {taken.name} already.
                {taken.name !== draft.name && ' Names that differ only in their capitals count as the same.'}
              </p>
            )}
          </div>

          <div className="field">
            <label htmlFor={`${formId}-description`}>
              <span>Description</span>
              <span className="field-kind">Optional</span>
            </label>
            <textarea
              id={`${formId}-description`}
              rows={3}
              value={description}
              maxLength={maxDescriptionLength}
              placeholder="What the tag means, and when a transformation gets it."
              onChange={(event) => setDescription(event.target.value)}
            />
          </div>

          <div className="field">
            <span className="field-label" id={`${formId}-color`}>
              <span>Color</span>
              <span className="field-kind">{color ?? 'None'}</span>
            </span>
            <div className="swatches" role="radiogroup" aria-labelledby={`${formId}-color`}>
              <label className="swatch none" title="None">
                <input
                  type="radio"
                  name={`${formId}-color`}
                  aria-label="None"
                  checked={color === null}
                  onChange={() => setColor(null)}
                />
                <span aria-hidden="true" />
              </label>
              {tagColors.map((each) => (
                <label key={each} className={`swatch tag-swatch tag-${each.toLowerCase()}`} title={each}>
                  <input
                    type="radio"
                    name={`${formId}-color`}
                    aria-label={each}
                    checked={color === each}
                    onChange={() => setColor(each)}
                  />
                  <span aria-hidden="true" />
                </label>
              ))}
            </div>
          </div>

          <div className="field">
            <span className="field-label">Preview</span>
            <div aria-label="The tag as it will look">
              <TagChip name={draft.name === '' ? 'gold' : draft.name} color={color} />
            </div>
          </div>

          {save.isError && <ErrorNote error={save.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={!canSave || save.isPending}>
            {save.isPending ? 'Saving…' : existing ? 'Save' : 'Create tag'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
