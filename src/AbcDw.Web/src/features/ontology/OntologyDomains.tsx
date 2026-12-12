import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  listDomains,
  ontologyKeys,
  previewRemoveDomain,
  removeDomain,
  type OntologyDomain,
} from '../../api/ontology'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { EmptyState, ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { DomainDialog } from './DomainDialog'
import { useOntologyOutlet } from './ontologyOutlet'

/**
 * The knowledge domains: the subjects the objects of the ontology are filed under. Each says
 * how many objects are filed under it, which is also the way to them: it narrows the lists on
 * the left to that domain. A domain is removed once nothing is filed under it.
 */
export function OntologyDomains() {
  const queryClient = useQueryClient()
  const { showDomain } = useOntologyOutlet()
  const domains = useQuery({ queryKey: ontologyKeys.domains, queryFn: listDomains })
  const [adding, setAdding] = useState(false)
  const [changing, setChanging] = useState<OntologyDomain | null>(null)
  const [removing, setRemoving] = useState<OntologyDomain | null>(null)

  return (
    <div className="detail">
      <header className="detail-header">
        <div>
          <div className="detail-title">
            <h2>Knowledge Domains</h2>
          </div>
          <p className="muted">
            The subjects the populations, relations, and rules are filed under, such as Sales or Finance. An object can
            be filed under several, and a domain has to be here before anything is filed under it.
          </p>
        </div>
        <div className="detail-actions">
          <button type="button" className="button primary" onClick={() => setAdding(true)}>
            <PlusIcon />
            New domain
          </button>
        </div>
      </header>

      {domains.isPending ? (
        <Loading label="Loading the knowledge domains…" />
      ) : domains.isError ? (
        <div className="pad">
          <ErrorNote error={domains.error} onRetry={() => domains.refetch()} />
        </div>
      ) : domains.data.length === 0 ? (
        <EmptyState title="There are no knowledge domains yet">
          Add one to file populations, relations, and rules under it.
        </EmptyState>
      ) : (
        <div className="detail-body">
          <div className="panel">
            <table className="grid plain">
              <thead>
                <tr>
                  <th scope="col"><span className="th-label">ID</span></th>
                  <th scope="col"><span className="th-label">Name</span></th>
                  <th scope="col"><span className="th-label">Description</span></th>
                  <th scope="col" className="num"><span className="th-label">Objects</span></th>
                  <th scope="col" className="actions"><span className="visually-hidden">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                {domains.data.map((domain) => (
                  <tr key={domain.id}>
                    <td className="mono">{domain.id}</td>
                    <td>{domain.name}</td>
                    <td className="wrap">{domain.description ?? <span className="null">none</span>}</td>
                    <td className="num">
                      {domain.objects === 0 ? (
                        0
                      ) : (
                        <button
                          type="button"
                          className="link-button"
                          title="Show them in the lists on the left"
                          aria-label={`Show the ${domain.objects} filed under ${domain.id}`}
                          onClick={() => showDomain(domain.id)}
                        >
                          {domain.objects.toLocaleString()}
                        </button>
                      )}
                    </td>
                    <td className="actions">
                      <button
                        type="button"
                        className="icon-button"
                        aria-label={`Change ${domain.id}`}
                        title="Change"
                        onClick={() => setChanging(domain)}
                      >
                        <PencilIcon />
                      </button>
                      <button
                        type="button"
                        className="icon-button danger"
                        aria-label={`Remove ${domain.id}`}
                        title="Remove"
                        onClick={() => setRemoving(domain)}
                      >
                        <TrashIcon />
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {adding && <DomainDialog existing={null} onClose={() => setAdding(false)} onSaved={() => setAdding(false)} />}
      {changing && (
        <DomainDialog key={changing.id} existing={changing} onClose={() => setChanging(null)} onSaved={() => setChanging(null)} />
      )}
      {removing && (
        <ConfirmChangeDialog
          title={`Remove knowledge domain ${removing.id}`}
          confirmLabel="Remove domain"
          danger
          preview={() => previewRemoveDomain(removing.id)}
          apply={() => removeDomain(removing.id)}
          onClose={() => setRemoving(null)}
          onDone={() => {
            setRemoving(null)
            void queryClient.invalidateQueries({ queryKey: ontologyKeys.all })
          }}
        >
          <p>
            The knowledge domain is taken away. It can go once nothing is filed under it: the objects that are filed
            under it are to be taken out of it first, each on its own page.
          </p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}
