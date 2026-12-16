import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import { isSettling, type Transformation } from '../../api/transformations'
import {
  checkAllValidations,
  listValidations,
  validationKeys,
  type ValidationListItem,
} from '../../api/validations'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PlusIcon } from '../../components/icons'
import { newValidationPathOf, validationPathOf } from './paths'
import { when } from './runText'
import { useValidationsChanged } from './useValidationsChanged'
import { SeverityBadge, StandingBadge } from './ValidationBadges'
import { ValidationDetail } from './ValidationDetail'
import { ForThoseWhoChange } from '../../shell/ForThoseWhoChange'
import { ChangeValidation, NewValidation } from './ValidationEditor'
import { levelText, summaryText, tookText } from './validationText'

/**
 * The validations of a transformation, inside their tab: the list of them, or the one the
 * address names, or the form to add or change one. Whichever it is, the transformation stays
 * in view above it.
 */
export function TransformationValidations({ transformation }: { transformation: Transformation }) {
  const [searchParams] = useSearchParams()
  const opened = searchParams.get('validation')

  if (opened === 'new') {
    return (
      <ForThoseWhoChange>
        <NewValidation transformation={transformation} />
      </ForThoseWhoChange>
    )
  }

  if (opened !== null && /^\d{1,4}$/.test(opened)) {
    const number = Number(opened)
    return searchParams.get('change') === 'true' ? (
      <ForThoseWhoChange>
        <ChangeValidation transformation={transformation} number={number} />
      </ForThoseWhoChange>
    ) : (
      <ValidationDetail key={number} transformation={transformation} number={number} />
    )
  }

  return <ValidationList transformation={transformation} />
}

/** Where a validation comes in the list: the ones that do not pass first, errors before warnings, then the ones that have yet to be checked. */
function rank(item: ValidationListItem): number {
  if (item.check === null) return 2
  if (item.check.outcome === 'Passed') return 3
  return item.severity === 'Error' ? 0 : 1
}

/** The validations of a transformation, the ones that do not pass first, with how each stands. */
function ValidationList({ transformation }: { transformation: Transformation }) {
  const id = transformation.id
  const queryClient = useQueryClient()
  const changed = useValidationsChanged(id)
  const validations = useQuery({
    queryKey: validationKeys.list(id),
    queryFn: () => listValidations(id),
    // While a refresh is checking them, the list keeps up with it.
    refetchInterval: isSettling(transformation.latestExecution) ? 2000 : false,
  })
  const checkAll = useMutation({
    mutationFn: () => checkAllValidations(id),
    onSuccess: (list) => queryClient.setQueryData(validationKeys.list(id), list),
    // Also when a check was refused halfway, what the others found is to be shown.
    onSettled: changed,
  })

  if (validations.isPending) {
    return <Loading label="Loading its validations…" />
  }

  if (validations.isError) {
    return (
      <div className="pad">
        <ErrorNote error={validations.error} onRetry={() => validations.refetch()} />
      </div>
    )
  }

  const { summary, items } = validations.data
  if (items.length === 0) {
    return (
      <EmptyState title="It has no validations yet">
        <p>
          A validation is a check on its rows, written as SQL that returns what fails: the rows of the table that fail,
          or what is wrong with them taken together, such as that there are none. Each one is checked every time the
          transformation is refreshed.
        </p>
        <Link className="button primary" to={newValidationPathOf(id)}>
          <PlusIcon />
          Add validation
        </Link>
      </EmptyState>
    )
  }

  return (
    <div className="tab-content scroll">
      <div className="validations-bar">
        <p>{summaryText(summary)}</p>
        <div className="toolbar-actions">
          <button type="button" className="button for-change" disabled={checkAll.isPending} onClick={() => checkAll.mutate()}>
            {checkAll.isPending ? 'Checking…' : 'Check all now'}
          </button>
          <Link className="button primary for-change" to={newValidationPathOf(id)}>
            <PlusIcon />
            Add validation
          </Link>
        </div>
      </div>
      {checkAll.isError && <ErrorNote error={checkAll.error} />}

      <div className="panel">
        <table className="grid plain">
          <thead>
            <tr>
              <th scope="col"><span className="th-label">#</span></th>
              <th scope="col"><span className="th-label">Validation</span></th>
              <th scope="col"><span className="th-label">Level</span></th>
              <th scope="col"><span className="th-label">Severity</span></th>
              <th scope="col"><span className="th-label">Standing</span></th>
              <th scope="col" className="num"><span className="th-label">Rows returned</span></th>
              <th scope="col"><span className="th-label">Checked</span></th>
              <th scope="col"><span className="th-label">Took</span></th>
            </tr>
          </thead>
          <tbody>
            {items
              .toSorted((a, b) => rank(a) - rank(b) || a.number - b.number)
              .map((item) => (
                <tr key={item.number}>
                  <td>{item.number}</td>
                  <td className="validation-name">
                    <Link to={validationPathOf(id, item.number)} title={item.description ?? undefined}>
                      {item.name}
                    </Link>
                  </td>
                  <td title={levelText[item.level].title}>{levelText[item.level].label}</td>
                  <td>
                    <SeverityBadge severity={item.severity} />
                  </td>
                  <td>
                    <StandingBadge check={item.check} severity={item.severity} />
                  </td>
                  <td className="num">{item.check?.failingRows?.toLocaleString() ?? '–'}</td>
                  <td>{when(item.check?.checkedAt ?? null)}</td>
                  <td>{item.check ? tookText(item.check.durationMs) : '–'}</td>
                </tr>
              ))}
          </tbody>
        </table>
      </div>
      <p className="muted detail-note">
        Each validation is SQL that returns what fails it, so it passes when it returns no rows. One of rows returns the
        rows of the table that fail. An aggregate one returns what is wrong with the rows taken together, such as that
        there are none. They are checked each time the transformation is refreshed, once its rows are published, and
        nothing they find stops the refresh. A validation that could not be checked counts as not passing.
      </p>
    </div>
  )
}
