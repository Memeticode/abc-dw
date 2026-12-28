import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import { getReport, removeReport, reportKeys, type SavedReport } from '../../api/reports'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { TrashIcon } from '../../components/icons'
import { RemoveDialog } from '../semanticLayer/RemoveDialog'
import { discardDraft, useReportDraft } from './drafts'
import { useChangedRevision } from './pages'
import { ReportEditor } from './ReportEditor'
import { ReportElements } from './ReportElements'
import { ReportErrors } from './ReportErrors'
import { ReportHistory } from './ReportHistory'
import { RevisionChanged } from './RevisionChanged'
import { reportsPath } from './words'

// The report itself comes first and is what the view opens on: the rest is about it.
const tabs = [
  { id: 'report', label: 'Report' },
  { id: 'definition', label: 'Definition' },
  { id: 'history', label: 'History' },
] as const

/** The report the address names. */
export function ReportDetail() {
  const { id = '' } = useParams()
  const report = useQuery({ queryKey: reportKeys.one(id), queryFn: () => getReport(id) })
  const draft = useReportDraft(id)

  if (report.isPending) {
    return <Loading label="Loading the report…" />
  }

  if (report.isError) {
    return report.error instanceof ApiError && report.error.status === 404 ? (
      <>
        <EmptyState title="There is no such report">
          Nothing is called <strong className="mono">{id}</strong>. It may have been removed. Pick another on the left.
        </EmptyState>
        {draft !== undefined && (
          // What was written of it is not lost with it: it stays to be copied until the person lets it go.
          <div className="pad report-left-behind">
            <p>What you wrote of it and did not save is still here:</p>
            <textarea className="mono report-definition" aria-label="What was written" readOnly rows={12} value={draft.text} />
            <button type="button" className="button" onClick={() => discardDraft(id)}>
              Discard what was written
            </button>
          </div>
        )}
      </>
    ) : (
      <div className="pad">
        <ErrorNote error={report.error} onRetry={() => report.refetch()} />
      </div>
    )
  }

  // A report that was saved again is opened anew, so that nothing read from the revision before stays. What was
  // written of it and not saved is kept apart, with the revision it was written from.
  return <Loaded key={`${id} ${report.data.revision}`} report={report.data} isDrafted={draft !== undefined} />
}

function Loaded({ report, isDrafted }: { report: SavedReport; isDrafted: boolean }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'report'
  const [removing, setRemoving] = useState(false)
  const { definition } = report
  const sourceKey = `kept:${report.id}:${report.revision}`
  const changedTo = useChangedRevision(sourceKey)

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2>{definition.title}</h2>
          <p className="muted">
            report: <span className="mono">{report.id}</span> · revision {report.revision}
            {!report.holds && ' · does not hold'}
            {isDrafted && ' · unsaved changes'}
          </p>
        </div>
        <div className="detail-actions">
          <button type="button" className="button danger for-change" onClick={() => setRemoving(true)}>
            <TrashIcon />
            Remove
          </button>
        </div>
      </header>

      <nav className="tabs" aria-label="Views of the report">
        {tabs.map((candidate) => (
          <Link
            key={candidate.id}
            to={{ search: candidate.id === 'report' ? '' : `?tab=${candidate.id}` }}
            className={candidate.id === tab ? 'active' : undefined}
            aria-current={candidate.id === tab ? 'page' : undefined}
          >
            {candidate.label}
          </Link>
        ))}
      </nav>

      {tab === 'report' && (
        <div className="tab-content scroll">
          {changedTo !== null && (
            <RevisionChanged
              report={report.id}
              latest={changedTo}
              says={`This report was saved again, and is at revision ${changedTo} now. What is shown here was read from revision ${report.revision}, and nothing more is read from it.`}
            />
          )}
          {!report.holds && (
            <ReportErrors
              errors={report.errors}
              says="The semantic layer has changed since this report was saved, and the report no longer holds against it. What it can still read is shown. To put it right, change its definition:"
            />
          )}
          <ReportElements definition={definition} source={{ report: report.id, revision: report.revision }} sourceKey={sourceKey} />
        </div>
      )}
      {tab === 'definition' && (
        <ReportEditor
          id={report.id}
          startsAs={JSON.stringify(definition, null, 2)}
          basedOn={report.revision}
          onSaved={() => void navigate({ search: '' })}
        />
      )}
      {tab === 'history' && <ReportHistory id={report.id} />}

      {removing && (
        <RemoveDialog
          title={`Remove report ${report.id}`}
          confirmLabel="Remove report"
          remove={(why) => removeReport(report.id, report.revision, why)}
          onClose={() => setRemoving(false)}
          onRemoved={() => {
            discardDraft(report.id)
            void queryClient.invalidateQueries({ queryKey: reportKeys.all })
            void navigate(reportsPath)
          }}
        >
          <p>This takes the report away for everyone. Its history stays, and a report saved under the same ID goes on from it.</p>
        </RemoveDialog>
      )}
    </div>
  )
}
