import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { kindAndSize } from '../../api/dataKinds'
import {
  dataSourceKeys,
  previewSetColumnComment,
  readingText,
  setColumnComment,
  type Dataset,
  type DatasetColumn,
} from '../../api/dataSources'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { PencilIcon } from '../../components/icons'
import { Section } from '../../components/Section'
import { EditColumnCommentDialog } from './EditColumnCommentDialog'

interface DatasetColumnsProps {
  dataset: Dataset
  /** The dataset's view, as text: what transformations read. */
  view: string
  /** The table or view that supplies the rows, as text. */
  backing: string
  /** What is to be said under a column's name besides its comments, by the column's name: that AbcDw added it, for one. */
  notes?: Record<string, string>
}

/**
 * The columns of a dataset, under their heading. First those it was registered with, each with
 * the comment the source keeps with it and the users' own, which can be changed here. Then the
 * columns of the table or view it reads that it does not have, as they are now.
 */
export function DatasetColumns({ dataset, view, backing, notes }: DatasetColumnsProps) {
  const queryClient = useQueryClient()

  // The form that is open, for the column whose comment is being changed. It stays open under
  // the confirmation, so that a change that cannot be made can be put right without typing it again.
  const [editing, setEditing] = useState<DatasetColumn | null>(null)

  // The comment the user asked for and has yet to confirm, or null to take the column's away.
  const [change, setChange] = useState<{ column: DatasetColumn; text: string | null } | null>(null)

  const others = dataset.otherColumns ?? []

  return (
    <>
      <Section title="Columns">
        <div className="panel">
          <table className="grid plain">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">Column</span>
                </th>
                <th scope="col">
                  <span className="th-label">Kind of value</span>
                </th>
                <th scope="col">
                  <span className="th-label">Allows null</span>
                </th>
                <th scope="col" className="actions">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {dataset.columns.map((column) => (
                <tr key={column.name}>
                  <td>
                    <span className="mono">{column.name}</span>
                    {notes?.[column.name] && <div className="muted">{notes[column.name]}</div>}
                    <ColumnComment origin="Source" text={column.sourceComment} />
                    <ColumnComment origin="User" text={column.comment} />
                  </td>
                  <td>
                    {kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}
                    {column.reading && <span className="muted">, read as {readingText[column.reading]}</span>}
                  </td>
                  <td>{column.isNullable ? 'Yes' : 'No'}</td>
                  <td className="actions">
                    <button
                      type="button"
                      className="icon-button for-change"
                      aria-label={`Edit the user comment on ${column.name}`}
                      title="Edit the user comment"
                      onClick={() => setEditing(column)}
                    >
                      <PencilIcon />
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
            {others.length > 0 && (
              <tbody>
                <tr>
                  <th scope="rowgroup" colSpan={4} className="rowgroup">
                    <span className="th-label">Not in the dataset</span>
                  </th>
                </tr>
                {others.map((column) => (
                  <tr key={column.name}>
                    <td>
                      <span className="mono">{column.name}</span>
                      <ColumnComment origin="Source" text={column.comment} />
                    </td>
                    {column.dataKind === null ? (
                      <td colSpan={2} className="muted">
                        Cannot be part of a dataset. {column.unusable}
                      </td>
                    ) : (
                      <>
                        <td>{kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}</td>
                        <td>{column.isNullable ? 'Yes' : 'No'}</td>
                      </>
                    )}
                    <td className="actions" />
                  </tr>
                ))}
              </tbody>
            )}
          </table>
        </div>

        <p className="muted detail-note">
          The columns are as they were registered, each under the name it has in{' '}
          <span className="mono">{backing}</span>. They are what a transformation that reads{' '}
          <span className="mono">{view}</span> can rely on.
          {others.length > 0 && (
            <>
              {' '}
              Those not in the dataset are in <span className="mono">{backing}</span> as it is now, and cannot be read
              through <span className="mono">{view}</span>.
            </>
          )}
        </p>
        <p className="muted detail-note">
          A source comment is the one <span className="mono">{backing}</span> keeps with the column, read as it is
          now, and can only be changed there. A user comment is kept in AbcDw, and the History tab has every revision
          of it.
        </p>
      </Section>

      {editing && (
        <EditColumnCommentDialog
          column={editing}
          backing={backing}
          onClose={() => setEditing(null)}
          onReview={(text) => setChange({ column: editing, text })}
        />
      )}

      {change && (
        <ConfirmChangeDialog
          title={
            change.text === null
              ? `Take away the comment on ${change.column.name}`
              : `Comment on ${change.column.name}`
          }
          confirmLabel={change.text === null ? 'Take comment away' : 'Save comment'}
          whyIsKeptIn="the history of the dataset"
          preview={() => previewSetColumnComment(dataset.sourceId, dataset.id, change.column.name, change.text)}
          apply={(_, why) => setColumnComment(dataset.sourceId, dataset.id, change.column.name, change.text, why)}
          onClose={() => setChange(null)}
          onDone={() => {
            setChange(null)
            setEditing(null)
            // The dataset's key holds the revisions of its comments as well.
            void queryClient.invalidateQueries({ queryKey: dataSourceKeys.dataset(dataset.sourceId, dataset.id) })
          }}
        >
          {change.text === null ? (
            <p>
              The column loses its user comment. What it said stays in the history of the dataset, as an earlier
              revision.
            </p>
          ) : (
            <>
              <p>
                {change.column.comment === null
                  ? 'The column is given this user comment:'
                  : 'The column has this user comment in place of the one it has, which stays in the history of the dataset:'}
              </p>
              <p className="quoted-comment">{change.text}</p>
            </>
          )}
        </ConfirmChangeDialog>
      )}
    </>
  )
}

/** A comment on a column, under its name, with where it comes from: the source, or the users. */
function ColumnComment({ origin, text }: { origin: 'Source' | 'User'; text: string | null }) {
  return text === null ? null : (
    <p className="column-comment">
      <span className="comment-origin">{origin}</span>
      {text}
    </p>
  )
}
