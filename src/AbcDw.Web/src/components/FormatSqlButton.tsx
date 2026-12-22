import { useMutation } from '@tanstack/react-query'
import { layOutSql } from './sqlFormat'

interface FormatSqlButtonProps {
  sql: string
  /** The engine the SQL is for, as the API names it. */
  engine: string | undefined
  /** Takes the SQL as it is laid out. Not called when it is laid out already, or could not be. */
  onFormatted: (sql: string) => void
}

/**
 * Lays the SQL of a form out over lines, which Shift+Alt+F does in the box itself. SQL that
 * cannot be laid out is left as it is, and the button says so.
 */
export function FormatSqlButton({ sql, engine, onFormatted }: FormatSqlButtonProps) {
  const layOut = useMutation({
    mutationFn: (written: string) => layOutSql(written, engine),
    onSuccess: (laidOut, written) => {
      if (laidOut.sql !== undefined && laidOut.sql !== written) onFormatted(laidOut.sql)
    },
  })

  return (
    <>
      <button
        type="button"
        className="button"
        title="Lays the SQL out over lines, with its keywords in capitals. Shift+Alt+F does the same in the box."
        disabled={sql.trim() === '' || layOut.isPending}
        onClick={() => layOut.mutate(sql)}
      >
        Format
      </button>
      {/* Why it could not be, for as long as the SQL is the one that could not be. */}
      {layOut.data?.why !== undefined && layOut.variables === sql && (
        <span className="field-hint" role="status">
          {layOut.data.why}
        </span>
      )}
    </>
  )
}
