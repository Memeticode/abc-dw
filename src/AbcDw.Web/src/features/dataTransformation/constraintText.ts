import type { Column } from '../../api/references'
import type { NewTransformationConstraint, TransformationConstraintKind } from '../../api/transformations'
import { describeCondition } from '../referenceData/checkText'

/** What each kind of constraint is called on the page. */
export const constraintKindLabels: Record<TransformationConstraintKind, string> = {
  Unique: 'Unique',
  Check: 'Check',
  ForeignKey: 'Foreign key',
}

/** That columns are unique, as it is said on the page: a constraint has no other name here. */
export const uniqueWords = (columns: string[]) =>
  columns.length === 1 ? `${columns[0]} is unique` : `${columns.join(', ')} are unique together`

/** That columns refer to the key of a reference or of another transformation, as it is said on the page. */
export const foreignKeyWords = (columns: string[], target: { kind: 'Reference' | 'Transformation'; id: string; columns: string[] }) =>
  `${columns.join(', ')} ${columns.length === 1 ? 'refers' : 'refer'} to ${target.columns.join(', ')} of ` +
  `${target.kind === 'Reference' ? 'reference' : 'transformation'} '${target.id}'`

/** What a constraint that is asked for would ask of the rows, in the words the server uses once it is added. */
export const describeNewConstraint = (constraint: NewTransformationConstraint, columns: Pick<Column, 'name' | 'dataKind'>[]) =>
  constraint.kind === 'Unique'
    ? uniqueWords(constraint.columns)
    : constraint.kind === 'ForeignKey'
      ? foreignKeyWords(constraint.columns, constraint.target)
      : describeCondition(constraint.condition, columns)
