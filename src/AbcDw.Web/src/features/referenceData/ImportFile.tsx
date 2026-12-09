import { useId, useRef, useState, type DragEvent } from 'react'
import type { ImportResult } from '../../api/references'
import { UploadIcon } from '../../components/icons'
import { delimiterName, fileSize, type ChosenFile, type DelimiterChoice, type FileSettings } from './importText'

interface ImportFileProps {
  file: ChosenFile | null
  /** Why the file that was chosen last could not be read, or null when it could. */
  unreadable: string | null
  settings: FileSettings
  /** The columns the cells of every line are taken to be for, in order, when the first line does not name them. */
  columnsWhenUnnamed: string[]
  /** What the server made of the file as it is read now, once it has said. */
  read: ImportResult | null
  onFile: (file: File) => void
  onSettings: (settings: FileSettings) => void
  disabled?: boolean
}

/**
 * Chooses a file of rows, by picking it or by dropping it here, and says how it is to be read:
 * its delimiter, which stands between the cells of a row, its quote, which goes round a cell
 * that needs it, and whether its first line names the columns. The first rows are shown as the server read them, so it can be seen
 * at a glance whether the file was taken apart as it was meant.
 */
export function ImportFile({
  file,
  unreadable,
  settings,
  columnsWhenUnnamed,
  read,
  onFile,
  onSettings,
  disabled = false,
}: ImportFileProps) {
  const id = useId()
  const input = useRef<HTMLInputElement>(null)
  const [isOver, setIsOver] = useState(false)

  const drop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault()
    setIsOver(false)
    const dropped = event.dataTransfer.files[0]
    if (dropped && !disabled) {
      onFile(dropped)
    }
  }

  return (
    <>
      <div
        className={isOver ? 'drop-zone over' : 'drop-zone'}
        onDragOver={(event) => {
          event.preventDefault()
          setIsOver(true)
        }}
        onDragLeave={() => setIsOver(false)}
        onDrop={drop}
      >
        <input
          ref={input}
          type="file"
          accept=".csv,.tsv,.txt,text/csv,text/plain,text/tab-separated-values"
          className="visually-hidden"
          tabIndex={-1}
          aria-hidden="true"
          onChange={(event) => {
            const chosen = event.target.files?.[0]

            // The field is emptied, so that choosing the same file again, once it is put right, is a change too.
            event.target.value = ''
            if (chosen) {
              onFile(chosen)
            }
          }}
        />
        {file ? (
          <p>
            <strong className="mono">{file.name}</strong> <span className="muted">{fileSize(file.size)}</span>
          </p>
        ) : (
          <p className="muted">Drop a CSV file here, or choose one.</p>
        )}
        <button type="button" className="button" disabled={disabled} onClick={() => input.current?.click()}>
          <UploadIcon />
          {file ? 'Choose another file' : 'Choose a file'}
        </button>
      </div>

      {unreadable && (
        <div className="note error" role="alert">
          <p>{unreadable}</p>
        </div>
      )}

      <div className="import-settings">
        <div className="field">
          <label htmlFor={`${id}-delimiter`}>Delimiter</label>
          <div className="import-delimiter">
            <select
              id={`${id}-delimiter`}
              value={settings.delimiter}
              disabled={disabled}
              title="The character between the cells of a row."
              onChange={(event) => onSettings({ ...settings, delimiter: event.target.value as DelimiterChoice })}
            >
              <option value="found">Found from the first line</option>
              <option value=",">Comma</option>
              <option value=";">Semicolon</option>
              <option value={'\t'}>Tab</option>
              <option value="|">Bar</option>
              <option value="other">Another character</option>
            </select>
            {settings.delimiter === 'other' && (
              <input
                type="text"
                className="mono"
                maxLength={1}
                size={2}
                aria-label="Another delimiter"
                value={settings.otherDelimiter}
                disabled={disabled}
                onChange={(event) => onSettings({ ...settings, otherDelimiter: event.target.value })}
              />
            )}
          </div>
        </div>
        <div className="field">
          <label htmlFor={`${id}-quote`}>Quote</label>
          <select
            id={`${id}-quote`}
            value={settings.quote}
            disabled={disabled}
            title="What a cell is put in when it holds what would otherwise end it: the delimiter, or the end of a line."
            onChange={(event) => onSettings({ ...settings, quote: event.target.value as FileSettings['quote'] })}
          >
            <option value={'"'}>Double quote</option>
            <option value="'">Single quote</option>
            <option value="">None</option>
          </select>
        </div>
        <label className="check-field">
          <input
            type="checkbox"
            checked={settings.hasHeader}
            disabled={disabled}
            onChange={(event) => onSettings({ ...settings, hasHeader: event.target.checked })}
          />
          The first line names the columns
        </label>
      </div>
      {!settings.hasHeader && (
        <p className="field-hint import-hint">
          The cells of every line are then taken to be, in order: <span className="mono">{columnsWhenUnnamed.join(', ')}</span>.
        </p>
      )}

      {read !== null && read.sample.length > 0 && (
        <>
          <h3>
            {read.sample.length === 1 ? 'The first row as it was read' : `The first ${read.sample.length} rows as they were read`}
          </h3>
          {settings.delimiter === 'found' && read.delimiter !== null && (
            <p className="field-hint import-hint">The file was read with {delimiterName(read.delimiter)} between the cells.</p>
          )}
          <div className="import-sample">
            <table className="grid plain">
              <thead>
                <tr>
                  {read.columns.map((column, at) => (
                    <th key={at} scope="col">
                      <span className="th-label mono">{column}</span>
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {read.sample.map((cells, row) => (
                  <tr key={row}>
                    {cells.map((cell, at) =>
                      cell === null ? (
                        <td key={at} className="null">
                          null
                        </td>
                      ) : (
                        <td key={at} title={cell.length > 40 ? cell : undefined}>
                          {cell}
                        </td>
                      ),
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </>
  )
}
