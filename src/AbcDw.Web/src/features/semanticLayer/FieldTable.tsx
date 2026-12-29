import type { ReactNode } from 'react'
import { KeyIcon } from '../../components/icons'

/** A field as its table shows it. */
export interface FieldRow {
  id: string
  name?: string
  description?: string
  /** Whether it is part of the key that tells one entity from another. */
  isKey?: boolean
  /** Where the field comes from, when what shows it did not declare it: said after its ID. */
  origin?: ReactNode
  /** What stands under each of the headings after ID and Name. */
  cells: ReactNode[]
}

/**
 * The fields of one kind that a definition has: each with its ID, with what it stands for
 * under it, what it is called, and what else its kind of field says. A key field has a key
 * before its ID, and a field that comes from elsewhere says from where after it.
 */
export function FieldTable({ label, headings, rows }: { label: string; headings: string[]; rows: FieldRow[] }) {
  return (
    <div className="panel">
      <table className="grid plain definition" aria-label={label}>
        <thead>
          <tr>
            {['ID', 'Name', ...headings].map((heading) => (
              <th key={heading} scope="col">
                <span className="th-label">{heading}</span>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.id}>
              <td className="wrap">
                <span className="mono">
                  {row.isKey && <KeyIcon />} {row.id}
                </span>
                {row.origin && <span className="field-origin">{row.origin}</span>}
                {row.description && <p className="column-comment">{row.description}</p>}
              </td>
              <td>{row.name ?? <span className="null">none</span>}</td>
              {row.cells.map((cell, index) => (
                <td key={index} className="wrap">
                  {cell}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
