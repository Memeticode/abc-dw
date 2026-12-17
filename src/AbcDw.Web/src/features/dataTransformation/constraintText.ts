import type { Column } from '../../api/references'
import type { NewTransformationConstraint } from '../../api/transformations'
import { describeCondition } from '../referenceData/checkText'

/** That columns are unique, as it is said on the page: a constraint has no other name here. */
export const uniqueWords = (columns: string[]) =>
  columns.length === 1 ? `${columns[0]} is unique` : `${columns.join(', ')} are unique together`

/** What a constraint that is asked for would ask of the rows, in the words the server uses once it is added. */
export const describeNewConstraint = (constraint: NewTransformationConstraint, columns: Pick<Column, 'name' | 'dataKind'>[]) =>
  constraint.kind === 'Unique' ? uniqueWords(constraint.columns) : describeCondition(constraint.condition, columns)
