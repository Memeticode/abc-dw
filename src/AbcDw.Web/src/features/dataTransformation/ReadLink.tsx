import { Link } from 'react-router'
import { relationText } from '../../api/dataSources'
import type { TransformationRead } from '../../api/transformations'
import { pathOf, readPath } from './paths'

/** Something an input or a validation reads, with the way to where it can be looked at. */
export function ReadLink({ read }: { read: TransformationRead }) {
  return (
    <li>
      {read.kind === 'SourceDataset' ? 'Dataset' : read.kind}{' '}
      <Link className="mono" to={read.kind === 'Transformation' ? pathOf(read.id) : readPath(read)}>
        {relationText(read.relation)}
      </Link>
    </li>
  )
}
