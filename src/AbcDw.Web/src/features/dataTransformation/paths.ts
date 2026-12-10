import type { TransformationRead } from '../../api/transformations'

// The addresses of the Data Transformation page, and of what a transformation reads elsewhere.

/** The page of a transformation. */
export const pathOf = (id: string) => `/data-transformation/transformations/${encodeURIComponent(id)}`

/** A transformation's dependencies: what it reads and what reads it. */
export const dependenciesPathOf = (id: string) => `${pathOf(id)}?tab=dependencies`

/** A transformation's validations, which are a tab of its page. */
export const validationsPathOf = (id: string) => `${pathOf(id)}?tab=validations`

/** One validation, which opens inside that tab. */
export const validationPathOf = (id: string, number: number) => `${validationsPathOf(id)}&validation=${number}`

/** The form for a validation that is yet to be added, inside that tab. */
export const newValidationPathOf = (id: string) => `${validationsPathOf(id)}&validation=new`

/** The form for changing a validation, inside that tab. */
export const changeValidationPathOf = (id: string, number: number) => `${validationPathOf(id, number)}&change=true`

/**
 * Where something an input reads can be looked at. For another transformation that is its
 * dependencies, so a chain can be followed from one to the next.
 */
export function readPath(read: TransformationRead) {
  if (read.kind === 'SourceDataset') {
    return `/data-sources/sources/${encodeURIComponent(read.sourceId ?? '')}/datasets/${encodeURIComponent(read.id)}`
  }

  return read.kind === 'Reference' ? `/reference-data/${encodeURIComponent(read.id)}` : dependenciesPathOf(read.id)
}
