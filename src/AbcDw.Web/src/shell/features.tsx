import type { ReactNode } from 'react'
import { DatabaseIcon, FlowIcon, LayersIcon, ReportIcon, SlidersIcon, TableIcon } from '../components/icons'

/** A feature of the application: a page of its own, reached from the navigation on the left. */
export interface Feature {
  /** The address of the feature's page. Everything of the feature is under it. */
  to: string
  label: string
  icon: ReactNode
}

/** The features of the application, in the order they are listed. */
export const features: Feature[] = [
  { to: '/administration', label: 'Administration', icon: <SlidersIcon /> },
  { to: '/reference-data', label: 'Reference Data', icon: <TableIcon /> },
  { to: '/data-sources', label: 'Data Sources', icon: <DatabaseIcon /> },
  { to: '/data-transformation', label: 'Data Transformation', icon: <FlowIcon /> },
  { to: '/semantic-layer', label: 'Semantic Layer', icon: <LayersIcon /> },
  { to: '/reports', label: 'Reports', icon: <ReportIcon /> },
]
