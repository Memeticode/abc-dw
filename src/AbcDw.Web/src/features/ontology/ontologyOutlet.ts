import { useOutletContext } from 'react-router'

/** What the page of the feature hands to the view that is open beside its lists. */
export interface OntologyOutlet {
  /** Narrows the lists on the left to what is filed under one knowledge domain. */
  showDomain: (id: string) => void
}

/** What the page of the feature hands to the view that asks. */
export const useOntologyOutlet = () => useOutletContext<OntologyOutlet>()
