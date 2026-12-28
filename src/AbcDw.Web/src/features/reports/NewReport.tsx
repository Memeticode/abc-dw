import { useNavigate } from 'react-router'
import { ReportEditor } from './ReportEditor'
import { reportPath } from './words'

/** What a new report starts as: every part a report has, with nothing in it yet. */
const starter = JSON.stringify(
  { schemaVersion: 1, id: '', title: '', queries: [], root: { id: 'body', kind: 'flow', children: [] } },
  null,
  2,
)

/**
 * A new report, written as its definition. Once it is saved it is opened as the report it
 * is. Until then what is written is kept while the browser tab is open, wherever else in the
 * application the person goes.
 */
export function NewReport() {
  const navigate = useNavigate()

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2>New report</h2>
          <p className="muted">
            Written as its definition: the queries it asks of the semantic layer, and the elements that show the answers.
            The agent writes one from what you ask it for.
          </p>
        </div>
      </header>
      <ReportEditor id={null} startsAs={starter} basedOn={null} onSaved={(id) => void navigate(reportPath(id))} />
    </div>
  )
}
