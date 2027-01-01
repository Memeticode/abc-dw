import type { DateRange, ReportDefinition, ReportParameter, ReportValues, SelectionKey } from '../../api/reports'

// What a reader sets of the parameters of a report, as the pages here hold it: which parameters
// a definition declares, and when two things that are set are the same thing.

/**
 * How long what is picked is left alone before it is applied, in milliseconds: long enough
 * that stepping through days with the keys, picking the second day right after the first, or
 * choosing three products one after another asks for the report once and not for every step.
 */
export const settle = 350

/** What one parameter is set to: a period, or the keys that are chosen. */
export type ParameterValue = DateRange | SelectionKey[]

/**
 * The parameters a report declares, as far as what is written can be shown: a definition that
 * is looked at before it is checked may say anything, and what is no parameter has no control.
 */
export function parametersOf(definition: ReportDefinition): ReportParameter[] {
  const declared: unknown = definition.parameters
  return Array.isArray(declared)
    ? declared.filter(
        (each): each is ReportParameter =>
          typeof each === 'object' &&
          each !== null &&
          (each.kind === 'dateRange' || (each.kind === 'selection' && typeof each.population === 'string')) &&
          typeof each.id === 'string' &&
          typeof each.label === 'string' &&
          Array.isArray(each.bindings),
      )
    : []
}

/**
 * Keys each once and in one order, so that the same keys are the same selection however they
 * were chosen: the rows read for them are kept and asked for under one name. Numbers come
 * before texts, each in their own order.
 */
export function keysInOrder(keys: readonly SelectionKey[]): SelectionKey[] {
  const numbers = [...new Set(keys.filter((key) => typeof key === 'number'))].sort((one, other) => one - other)
  const texts = [...new Set(keys.filter((key) => typeof key === 'string'))].sort()
  return [...numbers, ...texts]
}

/** Whether what is set is of the kind a parameter takes: keys for a selection, two days for a period. */
export const fits = (parameter: ReportParameter, value: ParameterValue | undefined): boolean =>
  value !== undefined && Array.isArray(value) === (parameter.kind === 'selection')

/** Whether two things a parameter can be set to are the same. Keys are compared in the order they are held in. */
export function sameValue(one: ParameterValue | undefined, other: ParameterValue | undefined): boolean {
  if (one === undefined || other === undefined) return one === other
  if (Array.isArray(one) || Array.isArray(other)) {
    return Array.isArray(one) && Array.isArray(other) && one.length === other.length && one.every((key, at) => key === other[at])
  }

  return one.from === other.from && one.through === other.through
}

/** What is set of the parameters that narrow one query, or undefined when nothing is. */
export function valuesOf(parameters: readonly ReportParameter[], applied: ReportValues, query: string): ReportValues | undefined {
  const narrowing = parameters.filter(
    (parameter) => fits(parameter, applied[parameter.id]) && parameter.bindings.some((binding) => binding?.query === query),
  )
  return narrowing.length === 0 ? undefined : Object.fromEntries(narrowing.map((parameter) => [parameter.id, applied[parameter.id]]))
}
