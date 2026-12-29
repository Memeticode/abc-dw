import { useQuery } from '@tanstack/react-query'
import { listExpressionFunctions, semanticKeys } from '../../api/semantic'
import { ErrorNote } from '../../components/Feedback'

/** How a formula is written, with the functions there are, folded away until it is asked for. */
export function FormulaHelp() {
  const functions = useQuery({ queryKey: semanticKeys.functions, queryFn: listExpressionFunctions, staleTime: Infinity })
  return (
    <details className="expression-help">
      <summary>How a formula is written</summary>
      <p>
        A field is written as its ID, and the way to a field of something it leads to with dots:{' '}
        <code>status</code>, <code>customer.country</code>. What is said of all the entities of a population is reached
        the same way through a field that leads to many of them: <code>orders.total-amount</code> is what the orders
        of each customer come to. A text
        stands between double quotes, and other values as
        they are: <code>&quot;open&quot;</code>, <code>42</code>, <code>1234.5</code>, <code>true</code>,{' '}
        <code>2026-03-01</code>. A function is written with what it is applied to in brackets:{' '}
        <code>equals(status, &quot;open&quot;)</code>, <code>sum(amount)</code>, <code>count()</code>,{' '}
        <code>multiply(quantity, unit-price)</code>. There are no signs between values: an ID may hold a hyphen, so
        everything is said by a function, sums and products too.
      </p>
      {functions.isError && <ErrorNote error={functions.error} onRetry={() => functions.refetch()} />}
      {functions.data && (
        <dl className="values">
          {functions.data.map((each) => (
            <div key={each.id}>
              <dt className="mono">{each.id}</dt>
              <dd>{each.does}</dd>
            </div>
          ))}
        </dl>
      )}
    </details>
  )
}
