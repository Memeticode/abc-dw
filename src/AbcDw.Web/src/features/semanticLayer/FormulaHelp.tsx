import { useQuery } from '@tanstack/react-query'
import { useId, useState } from 'react'
import {
  listExpressionFunctions,
  listExpressionOperations,
  pluralLabelOf,
  semanticKeys,
  singularLabelOf,
  type Population,
} from '../../api/semantic'
import { ErrorNote } from '../../components/Feedback'
import { entityFieldsOf, saidFieldsOf, type EntityField } from './fieldOrder'
import { kindHeldWord } from './words'

/**
 * What can stand before a dot in a formula of a population: the members at hand, or a field
 * of each one that leads to one entity or to many.
 */
interface Receiver {
  /** What is written. */
  written: string
  /** What it stands for, in words. */
  stands: string
  /** The population whose entities it gives, when there is one by the ID the field names. */
  gives: Population | undefined
  /** Whether it gives many of them. A field that leads to one gives that one. */
  isMany: boolean
}

/** What stands for the members at hand, where a population says something of all of them. */
const members = 'members()'

/** What one entity of a population is called, or words for it while its form has neither a name nor an ID yet. */
const oneOf = (population: Population) => singularLabelOf(population).trim() || 'of them'

/** What can stand before a dot in the formulas of a population, the members at hand first. */
function receiversOf(of: Population, populations: Population[]): Receiver[] {
  const one = oneOf(of)
  const all = pluralLabelOf(of).trim()
  return [
    { written: members, stands: all === '' ? 'whichever of them are asked' : `whichever ${all} are asked`, gives: of, isMany: true },
    ...entityFieldsOf(of).flatMap((field): Receiver[] => {
      // A field of a form that has no ID yet is nothing to write.
      if (field.id.trim() === '' || field.type === 'attribute') return []
      if (field.type === 'population') {
        const led = populations.find((each) => each.pluralId === field.target)
        return [{ written: field.id, stands: `the ${led ? pluralLabelOf(led) : field.target} of one ${one}`, gives: led, isMany: true }]
      }

      const led = populations.find((each) => each.singularId === field.target)
      return [{ written: field.id, stands: `the ${led ? singularLabelOf(led) : field.target} of one ${one}`, gives: led, isMany: false }]
    }),
  ]
}

/** What a field of one entity holds or leads to, in words. */
function heldBy(field: EntityField, populations: Population[]): string {
  if (field.type === 'attribute') return kindHeldWord(field.kind, field.forms)
  if (field.type === 'relation') {
    const led = populations.find((each) => each.singularId === field.target)
    return `Leads to one ${led ? singularLabelOf(led) : field.target}`
  }

  const led = populations.find((each) => each.pluralId === field.target)
  return `Leads to many ${led ? pluralLabelOf(led) : field.target}`
}

/** Things to write under what they are, each with what it is. */
function Names({ label, rows }: { label: string; rows: { written: string; is: string }[] }) {
  return (
    <section aria-label={label}>
      <h4>{label}</h4>
      {rows.length === 0 ? (
        <p className="muted">Nothing yet.</p>
      ) : (
        <dl className="values">
          {rows.map((row) => (
            <div key={row.written}>
              <dt className="mono">{row.written}</dt>
              <dd>{row.is}</dd>
            </div>
          ))}
        </dl>
      )}
    </section>
  )
}

/**
 * How a formula is written, with what there is to write, folded away until it is asked for:
 * what stands before a dot, with what can follow it and what a name between its brackets can
 * be, what can be done with many entities, and the functions.
 *
 * @param of The population whose formulas are written, as its form has it.
 * @param populations Every population there is, that one among them as its form has it.
 */
export function FormulaHelp({ of, populations }: { of: Population; populations: Population[] }) {
  const id = useId()
  const functions = useQuery({ queryKey: semanticKeys.functions, queryFn: listExpressionFunctions, staleTime: Infinity })
  const operations = useQuery({ queryKey: semanticKeys.operations, queryFn: listExpressionOperations, staleTime: Infinity })
  const [before, setBefore] = useState(members)

  const receivers = receiversOf(of, populations)
  // A field that was chosen and is gone from the form since gives way to the members at hand.
  const chosen = receivers.find((each) => each.written === before) ?? receivers[0]
  const led = chosen.gives
  const fieldsOfOne = (population: Population) =>
    entityFieldsOf(population)
      .filter((field) => field.id.trim() !== '')
      .map((field) => ({ written: field.id, is: heldBy(field, populations) }))
  const said = led === undefined ? [] : saidFieldsOf(led).filter((field) => field.id.trim() !== '')
  const subsets = said.flatMap((field) =>
    field.type === 'subset' ? [{ written: `.${field.id}`, is: 'A subset: some of them, of which more can be taken or asked.' }] : [],
  )
  const attributes = said.flatMap((field) => (field.type === 'attribute' ? [field] : []))
  const done = (operations.data ?? []).map((each) => ({ written: `.${each.written}`, is: each.does }))

  return (
    <details className="expression-help">
      <summary>How a formula is written</summary>
      <p>
        A field is written as its ID, and the way to a field of something it leads to with dots:{' '}
        <code>status</code>, <code>customer.country</code>. A text stands between double quotes, and other values as
        they are: <code>&quot;open&quot;</code>, <code>42</code>, <code>1234.5</code>, <code>true</code>,{' '}
        <code>2026-03-01</code>. A function is written with what it is applied to in brackets:{' '}
        <code>equals(status, &quot;open&quot;)</code>, <code>multiply(quantity, unit-price)</code>. There are no signs
        between values: an ID may hold a hyphen, so everything is said by a function, sums and products too.
      </p>
      <p>
        What is made of many says which, before a dot. In what is said of all of them, <code>members()</code> stands
        for whichever of them are asked: <code>members().count()</code>, <code>members().sum(amount)</code>, and for
        some of them <code>members().where(is-open).count()</code>. For each one, a field that leads to many gives
        them: <code>orders.count()</code>, <code>orders.where(is-open).sum(amount)</code>. A name between the brackets
        is a field of one of them. After the dot, a name without brackets is what their population says of all of
        them: a subset, as in <code>orders.open-orders</code>, or an attribute, which is then worked out over them, as
        in <code>orders.total-amount</code> and <code>orders.open-orders.total-amount</code>. Another field said of all
        of them stands by its bare name: <code>divide(total-amount, order-count)</code>.
      </p>

      <div className="receiver">
        <label htmlFor={`${id}-before`}>What stands before the dot</label>
        <select id={`${id}-before`} value={chosen.written} onChange={(event) => setBefore(event.target.value)}>
          {receivers.map((each) => (
            <option key={each.written} value={each.written}>
              {each.written}: {each.stands}
            </option>
          ))}
        </select>
      </div>
      {operations.isError && <ErrorNote error={operations.error} onRetry={() => operations.refetch()} />}
      {led === undefined ? (
        <p className="muted">
          <span className="mono">{chosen.written}</span> leads to a population that is not there, so nothing says what
          can follow it.
        </p>
      ) : chosen.isMany ? (
        <>
          <Names
            label={`After ${chosen.written} and a dot`}
            rows={[
              ...subsets,
              // What a population says of all its members is read off many of them by its name. Where they are the
              // members at hand, it stands by its bare name, with nothing before it.
              ...(chosen.written === members
                ? []
                : attributes.map((field) => ({
                    written: `.${field.id}`,
                    is: `${kindHeldWord(field.kind, field.forms)}, worked out over them.`,
                  }))),
              ...done,
            ]}
          />
          {chosen.written === members && (
            <Names
              label="By its bare name, without members()"
              rows={attributes.map((field) => ({
                written: field.id,
                is: `${kindHeldWord(field.kind, field.forms)}, said of the same ones.`,
              }))}
            />
          )}
          <Names label={`Between the brackets, a field of one ${oneOf(led)}`} rows={fieldsOfOne(led)} />
        </>
      ) : (
        <Names
          label={`After ${chosen.written} and a dot`}
          rows={fieldsOfOne(led).map((row) => ({ written: `.${row.written}`, is: row.is }))}
        />
      )}

      {functions.isError && <ErrorNote error={functions.error} onRetry={() => functions.refetch()} />}
      {functions.data && <Names label="Functions" rows={functions.data.map((each) => ({ written: each.id, is: each.does }))} />}
    </details>
  )
}
