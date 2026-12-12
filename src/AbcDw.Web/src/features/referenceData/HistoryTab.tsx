import type { Reference } from '../../api/references'
import { Section } from '../../components/Section'
import { ChangesTab } from './ChangesTab'
import { DefinitionHistory } from './DefinitionHistory'

/**
 * How the reference came to be what it is, in two parts that fold away: what was done to its
 * definition, and what was done to its rows.
 */
export function HistoryTab({ reference }: { reference: Reference }) {
  return (
    <div className="tab-content scroll">
      <Section title="Definition">
        <DefinitionHistory reference={reference} />
      </Section>
      <Section title="Rows">
        <ChangesTab reference={reference} />
      </Section>
    </div>
  )
}
