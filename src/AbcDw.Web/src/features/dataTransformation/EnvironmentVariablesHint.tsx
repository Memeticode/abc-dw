import { useQuery } from '@tanstack/react-query'
import { Fragment } from 'react'
import { administrationKeys, listEnvironmentVariables } from '../../api/administration'

/**
 * What stands under a box for SQL about environment variables: how the SQL names one, and
 * which there are, each with its kind and its value when it is pointed at. A deployment whose
 * variables cannot be read is told how a variable is named, and no more.
 */
export function EnvironmentVariablesHint() {
  const variables = useQuery({
    queryKey: administrationKeys.environmentVariables,
    queryFn: listEnvironmentVariables,
    retry: false,
  })
  const there = variables.data ?? []

  return (
    <p className="field-hint">
      Where a value differs from one deployment to the next, name an environment variable with the tag{' '}
      <span className="mono">{'{env:name}'}</span>, without quotes: the database is given the variable&rsquo;s value
      there, as a value of its kind.{' '}
      {there.length === 0 ? (
        'Variables are set under Environment on the Administration page.'
      ) : (
        <>
          The variables are{' '}
          {there.map((variable, index) => (
            <Fragment key={variable.name}>
              {index > 0 && ', '}
              <span className="mono" title={`${variable.kind}: ${variable.value}${variable.description ? `\n${variable.description}` : ''}`}>
                {variable.name}
              </span>
            </Fragment>
          ))}
          .
        </>
      )}
    </p>
  )
}
