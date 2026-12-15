import type { EnvironmentSettings } from '../api/administration'
import { WarehouseIcon } from '../components/icons'
import { nameOf, shownTagOf } from './environment'

/**
 * What names the deployment at the top of the navigation: the mark of the application, the
 * name, and under the name the tag. It is the content of the button there, and of the picture
 * of that button on the Administration page, so that the two cannot differ.
 *
 * The tag has a line of its own because the navigation is narrow: beside a name of any length
 * one of the two would be cut short, and the tag is the one that must be read at a glance.
 */
export function Brand({ environment }: { environment: EnvironmentSettings }) {
  const tag = shownTagOf(environment)
  return (
    <>
      <WarehouseIcon />
      <span className="brand-text">
        <span className="brand-name">{nameOf(environment)}</span>
        {tag !== null && <span className="brand-tag">{tag}</span>}
      </span>
    </>
  )
}
