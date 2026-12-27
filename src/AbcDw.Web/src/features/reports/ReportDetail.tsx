import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { ApiError } from '../../api/client'
import { getReport, removeReport, reportKeys, type SavedReport } from '../../api/reports'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { TrashIcon } from '../../components/icons'
import { RemoveDialog } from '../semanticLayer/RemoveDialog'
import { ReportEditor } from './ReportEditor'
import { ReportElements } from './ReportElements'
import { ReportErrors } from './ReportErrors'
import { ReportHistory } from './ReportHistory'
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

  if (report.isPending) {
    return <Loading label="Loading the report…" />
  }

  if (report.isError) {
    return report.error instanceof ApiError && report.error.status === 404 ? (
      <EmptyState title="There is no such report">
        Nothing is called <strong className="mono">{id}</strong>. It may have been removed. Pick another on the left.
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={report.error} onRetry={() => report.refetch()} />
      </div>
    )
  }

  // A report that was saved again is opened anew, so that nothing written against the revision before stays.
  return <Loaded key={`${id} ${report.data.revision}`} report={report.data} />
}

function Loaded({ report }: { report: SavedReport }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [searchParams] = useSearchParams()
  const tab = tabs.find((candidate) => candidate.id === searchParams.get('tab'))?.id ?? 'report'
  const [removing, setRemoving] = useState(false)
  const { definition } = report

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <h2>{definition.title}</h2>
          <p className="muted">
            report: <span className="mono">{report.id}</span> · revision {report.revision}
            {!report.holds && ' · does not hold'}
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
          {!report.holds && (
            <ReportErrors
              errors={report.errors}
              says="The semantic layer has changed since this report was saved, and the report no longer holds against it. What it can still read is shown. To put it right, change its definition:"
            />
          )}
          <ReportElements
            definition={definition}
            source={{ report: report.id }}
            sourceKey={`kept:${report.id}:${report.revision}`}
          />
        </div>
      )}
      {tab === 'definition' && (
        <ReportEditor
          startsAs={JSON.stringify(definition, null, 2)}
          basedOn={report.revision}
          onSaved={() => void navigate({ search: '' })}
          onReadAgain={() => void queryClient.invalidateQueries({ queryKey: reportKeys.one(report.id) })}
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
