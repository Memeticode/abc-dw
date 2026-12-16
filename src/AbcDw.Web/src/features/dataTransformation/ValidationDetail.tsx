import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { ApiError } from '../../api/client'
import { kindAndSize } from '../../api/dataKinds'
import { relationText } from '../../api/dataSources'
import { isSettling, type Transformation } from '../../api/transformations'
import {
  checkValidation,
  getValidation,
  getValidationRows,
  listValidationChecks,
  previewRemoveValidation,
  removeValidation,
  validationKeys,
  type Validation,
  type ValidationCheck,
  type ValidationLevel,
} from '../../api/validations'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { ChevronLeftIcon, TrashIcon } from '../../components/icons'
import { Pager } from '../../components/Pager'
import { PagedRows } from '../dataSources/PagedRows'
import { changeValidationPathOf, validationsPathOf } from './paths'
import { ReadLink } from './ReadLink'
import { when } from './runText'
import { useValidationsChanged } from './useValidationsChanged'
import { LevelBadge, SeverityBadge, StandingBadge } from './ValidationBadges'
import { countedText, levelText, tookText } from './validationText'

type View = 'rows' | 'definition' | 'checks'

/** What can be shown of a validation. What it returns is called by what its level makes of it. */
const viewsOf = (level: ValidationLevel): { id: View; label: string }[] => [
  { id: 'rows', label: levelText[level].returned },
  { id: 'definition', label: 'Definition' },
  { id: 'checks', label: 'Checks' },
]

/** What the check that holds for a validation found, in a sentence. */
function resultText(check: ValidationCheck | null, level: ValidationLevel): string {
  if (check === null) {
    return 'It has not been checked since its SQL or the rows of the transformation last changed.'
  }

  const asked = `${when(check.checkedAt)}${check.checkedBy ? ` by ${check.checkedBy}` : ''}, ${
    check.executionId === null ? 'on request' : 'after a refresh'
  }`
  if (check.outcome === 'Broken') {
    return `It could not be checked ${asked}. ${check.reason ?? ''}`
  }

  return `${countedText(level, check.failingRows ?? 0)} when it was checked ${asked}. That took ${tookText(check.durationMs)}.`
}

/**
 * One validation of a transformation, inside the tab of its validations: how it stands, what
 * it returns now, which is what fails it, its definition, and the checks that were made of
 * it. It can be checked, changed, and removed from here.
 */
export function ValidationDetail({ transformation, number }: { transformation: Transformation; number: number }) {
  const id = transformation.id
  const location = useLocation()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const changed = useValidationsChanged(id)
  const [view, setView] = useState<View>('rows')
  const [removing, setRemoving] = useState(false)
  const validation = useQuery({
    queryKey: validationKeys.one(id, number),
    queryFn: () => getValidation(id, number),
    // While a refresh is checking it, the view keeps up.
    refetchInterval: isSettling(transformation.latestExecution) ? 2000 : false,
  })
  const check = useMutation({
    mutationFn: () => checkValidation(id, number),
    // What was found is shown at once, and everything else it changes is then read again.
    onSuccess: (found) =>
      queryClient.setQueryData<Validation>(validationKeys.one(id, number), (was) => was && { ...was, check: found }),
    onSettled: changed,
  })

  // A validation that was saved with other SQL has yet to be checked, and the form asks for
  // that on its way here. It is checked once it has been read: a check that ended while the
  // validation was still being read would be overtaken by what was read before it. The
  // request is then taken out of the address, so that coming back to it does not check again.
  const checkOnArrival = (location.state as { checkNow?: boolean } | null)?.checkNow === true
  const loaded = validation.data !== undefined
  const asked = useRef(false)
  const { mutate: checkNow } = check
  useEffect(() => {
    if (checkOnArrival && loaded && !asked.current) {
      asked.current = true
      checkNow()
      void navigate({ pathname: location.pathname, search: location.search }, { replace: true, state: null })
    }
  }, [checkOnArrival, loaded, checkNow, navigate, location.pathname, location.search])

  if (validation.isPending) {
    return <Loading label="Loading the validation…" />
  }

  if (validation.isError) {
    return validation.error instanceof ApiError && validation.error.status === 404 ? (
      <EmptyState title="There is no such validation">
        <Link to={validationsPathOf(id)}>See the validations of {id}.</Link>
      </EmptyState>
    ) : (
      <div className="pad">
        <ErrorNote error={validation.error} onRetry={() => validation.refetch()} />
      </div>
    )
  }

  const data = validation.data
  const removed = data.removedAt !== null

  return (
    <div className="tab-content">
      <div className="validation-header">
        <div>
          <Link className="back-link" to={validationsPathOf(id)}>
            <ChevronLeftIcon />
            Validations
          </Link>
          <div className="detail-title">
            <h3>
              {data.number} · {data.name}
            </h3>
            <LevelBadge level={data.level} />
            <SeverityBadge severity={data.severity} />
            {removed ? (
              <span className="badge">Removed</span>
            ) : check.isPending ? (
              <span className="badge event-updated">Checking…</span>
            ) : (
              <StandingBadge check={data.check} severity={data.severity} />
            )}
          </div>
          {data.description && <p className="muted">{data.description}</p>}
          <p className="muted">
            {removed
              ? `It was removed ${when(data.removedAt)}${data.removedBy ? ` by ${data.removedBy}` : ''}. Its view is gone, and its checks can still be read.`
              : resultText(data.check, data.level)}
          </p>
        </div>
        {!removed && (
          <div className="detail-actions">
            <button type="button" className="button for-change" disabled={check.isPending} onClick={() => check.mutate()}>
              {check.isPending ? 'Checking…' : 'Check now'}
            </button>
            {/* The transformation is changed and removed from the buttons above these, so these say what they are of. */}
            <Link className="button for-change" to={changeValidationPathOf(id, number)}>
              Change validation
            </Link>
            <button type="button" className="button danger for-change" onClick={() => setRemoving(true)}>
              <TrashIcon />
              Remove validation
            </button>
          </div>
        )}
      </div>

      {check.isError && (
        <div className="tab-note">
          <ErrorNote error={check.error} />
        </div>
      )}
      {data.problems.length > 0 && (
        <div className="note warning tab-note" role="alert">
          <p>
            <strong>The database no longer agrees with what was registered.</strong>
          </p>
          <ul>
            {data.problems.map((problem) => (
              <li key={problem}>{problem}</li>
            ))}
          </ul>
        </div>
      )}

      <div className="validation-views">
        <div className="choice" role="group" aria-label="What to show of the validation">
          {viewsOf(data.level).map((each) => (
            <button key={each.id} type="button" aria-pressed={view === each.id} onClick={() => setView(each.id)}>
              {each.label}
            </button>
          ))}
        </div>
      </div>

      {view === 'rows' &&
        (removed ? (
          <EmptyState title="It was removed">Its view is gone, so there are no rows to read.</EmptyState>
        ) : (
          <PagedRows
            columns={data.columns}
            keyOf={(request) => validationKeys.rows(id, number, request)}
            read={(request) => getValidationRows(id, number, request)}
            empty={
              <EmptyState title={data.level === 'Row' ? 'No row fails it now' : 'It returns nothing now'}>
                Its SQL returns no rows at the moment, which is what passing means.
              </EmptyState>
            }
          />
        ))}

      {view === 'definition' && <Definition validation={data} />}

      {view === 'checks' && <Checks id={id} number={number} level={data.level} />}

      {removing && (
        <ConfirmChangeDialog
          title={`Remove validation ${number} of ${id}`}
          confirmLabel="Remove validation"
          danger
          whyIsKeptIn="the history of the validation"
          preview={() => previewRemoveValidation(id, number)}
          apply={(_, why) => removeValidation(id, number, why)}
          onClose={() => setRemoving(false)}
          onDone={() => {
            // The list is read again before it is shown, so that it does not show the one that is
            // gone, and nothing more is asked of that one, whose rows can no longer be read.
            queryClient.removeQueries({ queryKey: validationKeys.list(id), exact: true })
            queryClient.removeQueries({ queryKey: validationKeys.one(id, number) })
            changed()
            void navigate(validationsPathOf(id))
          }}
        >
          <p>
            This drops the view <span className="mono">{relationText(data.view)}</span>, and the validation is no longer
            checked or counted. The record of it and of its checks stays, and its number is not given to another.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

/** What a validation is: its SQL, the view it is kept as, the columns of each row it returns, and what it reads. */
function Definition({ validation }: { validation: Validation }) {
  return (
    <div className="tab-content scroll">
      <h3>SQL</h3>
      <pre className="sql-text">{validation.sql}</pre>
      <p className="muted detail-note">
        Kept as the view <span className="mono">{relationText(validation.view)}</span> · revision {validation.revision}{' '}
        · added {when(validation.createdAt)}
        {validation.createdBy && <> by {validation.createdBy}</>}
        {validation.changedAt !== validation.createdAt && (
          <>
            {' '}
            · last changed {when(validation.changedAt)}
            {validation.changedBy && <> by {validation.changedBy}</>}
          </>
        )}
      </p>

      <h3>Returns</h3>
      {validation.columns.length === 0 ? (
        <p className="muted">Its view is not there, so what it returns cannot be told.</p>
      ) : (
        <div className="panel">
          <table className="grid plain">
            <thead>
              <tr>
                <th scope="col"><span className="th-label">Column</span></th>
                <th scope="col"><span className="th-label">Kind of value</span></th>
              </tr>
            </thead>
            <tbody>
              {validation.columns.map((column) => (
                <tr key={column.name}>
                  <td className="mono">{column.name}</td>
                  <td>{kindAndSize(column.dataKind, column.maxLength, column.precision, column.scale)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <div>
        <h3>Reads</h3>
        {validation.reads.length === 0 ? (
          <p className="muted">Nothing that can be told.</p>
        ) : (
          <ul>
            {validation.reads.map((read) => (
              <ReadLink key={relationText(read.relation)} read={read} />
            ))}
          </ul>
        )}
      </div>
    </div>
  )
}

/** The checks that were made of a validation, the newest first, whatever they found. */
function Checks({ id, number, level }: { id: string; number: number; level: ValidationLevel }) {
  const [page, setPage] = useState(0)
  const [pageSize, setPageSize] = useState(25)
  const checks = useQuery({
    queryKey: validationKeys.checks(id, number, pageSize, page * pageSize),
    queryFn: () => listValidationChecks(id, number, pageSize, page * pageSize),
  })

  if (checks.isPending) {
    return <Loading label="Loading its checks…" />
  }

  if (checks.isError) {
    return (
      <div className="pad">
        <ErrorNote error={checks.error} onRetry={() => checks.refetch()} />
      </div>
    )
  }

  if (checks.data.totalCount === 0) {
    return <EmptyState title="It has not been checked yet">It is checked when it is asked for, and each time the transformation is refreshed.</EmptyState>
  }

  return (
    <div className="tab-content scroll">
      <div className="panel">
        <table className="grid plain">
          <thead>
            <tr>
              <th scope="col"><span className="th-label">Checked</span></th>
              <th scope="col"><span className="th-label">Found</span></th>
              <th scope="col" className="num"><span className="th-label">{levelText[level].counted}</span></th>
              <th scope="col"><span className="th-label">Revision</span></th>
              <th scope="col"><span className="th-label">Asked for</span></th>
              <th scope="col"><span className="th-label">Took</span></th>
              <th scope="col"><span className="th-label">Why</span></th>
            </tr>
          </thead>
          <tbody>
            {checks.data.items.map((each) => (
              <tr key={each.id}>
                <td>{when(each.checkedAt)}</td>
                <td>
                  <StandingBadge check={each} severity={each.severity} />
                </td>
                <td className="num">{each.failingRows?.toLocaleString() ?? '–'}</td>
                <td>{each.revision}</td>
                <td>
                  {each.executionId === null ? 'On request' : 'After a refresh'}
                  {each.checkedBy && <span className="muted"> · {each.checkedBy}</span>}
                </td>
                <td>{tookText(each.durationMs)}</td>
                <td className="reason">{each.reason ?? ''}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <Pager
        page={page}
        pageSize={pageSize}
        total={checks.data.totalCount}
        noun="checks"
        onPage={setPage}
        onPageSize={(size) => {
          setPageSize(size)
          setPage(0)
        }}
      />
    </div>
  )
}
