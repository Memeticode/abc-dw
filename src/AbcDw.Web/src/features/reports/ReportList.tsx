import { useQuery } from '@tanstack/react-query'
import { useState, type CSSProperties } from 'react'
import { NavLink, useNavigate } from 'react-router'
import { listReports, reportKeys } from '../../api/reports'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon, SearchIcon } from '../../components/icons'
import { useIsDrafted } from './drafts'
import { newReportPath, reportPath } from './words'

/**
 * The reports there are, with a way to find one by its title or its ID and to write a new
 * one. A report that no longer holds against the semantic layer is marked, so that it is
 * seen before it is opened, and so is one of which something is written and not saved, the
 * new one among them.
 */
export function ReportList() {
  const reports = useQuery({ queryKey: reportKeys.list, queryFn: listReports })
  const navigate = useNavigate()
  const isDrafted = useIsDrafted()
  const [search, setSearch] = useState('')

  const wanted = search.trim().toLowerCase()
  const shown = (reports.data ?? []).filter(
    (report) => wanted === '' || report.id.includes(wanted) || report.title.toLowerCase().includes(wanted),
  )

  return (
    <aside className="list-pane" aria-label="Reports">
      <section className="list-pane-section">
        <header className="list-pane-header">
          <h2>Reports</h2>
          <button type="button" className="button primary small" disabled={!reports.isSuccess} onClick={() => void navigate(newReportPath)}>
            <PlusIcon />
            New
          </button>
        </header>

        <label className="search">
          <SearchIcon />
          <input
            type="search"
            placeholder="Find a report"
            aria-label="Find a report"
            value={search}
            onChange={(event) => setSearch(event.target.value)}
          />
        </label>

        {isDrafted(null) && (
          <ul className="tree">
            <li>
              <div className="tree-row" style={{ '--level': 0 } as CSSProperties}>
                <NavLink
                  to={newReportPath}
                  className={({ isActive }) => (isActive ? 'tree-link active' : 'tree-link')}
                  title="A new report that is written and not saved."
                >
                  <span className="tree-name plain">New report</span>
                  <span className="badge warn">Unsaved</span>
                </NavLink>
              </div>
            </li>
          </ul>
        )}

        {reports.isPending ? (
          <Loading label="Loading the reports…" />
        ) : reports.isError ? (
          <div className="pad">
            <ErrorNote error={reports.error} onRetry={() => reports.refetch()} />
          </div>
        ) : shown.length === 0 ? (
          <p className="list-pane-empty">
            {reports.data.length === 0 ? 'There are no reports yet.' : 'No report has that in its title or its ID.'}
          </p>
        ) : (
          <ul className="tree">
            {shown.map((report) => (
              <li key={report.id}>
                <div className="tree-row" style={{ '--level': 0 } as CSSProperties}>
                  <NavLink
                    to={reportPath(report.id)}
                    className={({ isActive }) => (isActive ? 'tree-link active' : 'tree-link')}
                    title={report.holds ? report.id : `${report.id}\n\nIt no longer holds against the semantic layer.`}
                  >
                    <span className="tree-name plain">{report.title}</span>
                    {!report.holds && <span className="badge event-deleted">Does not hold</span>}
                    {isDrafted(report.id) && <span className="badge warn">Unsaved</span>}
                  </NavLink>
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>
    </aside>
  )
}
