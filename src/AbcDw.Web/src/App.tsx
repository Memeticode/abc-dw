import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { BrowserRouter, Link, Navigate, Route, Routes } from 'react-router'
import { ApiError, onSessionEnded } from './api/client'
import { sessionKeys } from './api/session'
import { EmptyState } from './components/Feedback'
import {
  AdministrationPage,
  AgentsSection,
  DatabaseSection,
  EnvironmentSection,
  SecretsSection,
  UsersSection,
} from './features/administration/AdministrationPage'
import { ConnectionDetail, ThisDatabaseConnection } from './features/dataSources/ConnectionDetail'
import { ConnectionsView } from './features/dataSources/ConnectionsView'
import { DataSourceDetail } from './features/dataSources/DataSourceDetail'
import { DataSourcesPage, DataSourcesStart } from './features/dataSources/DataSourcesPage'
import { DatasetDetail } from './features/dataSources/DatasetDetail'
import { DirectoryConnectionDetail } from './features/dataSources/DirectoryConnectionDetail'
import { RelationPreview } from './features/dataSources/RelationPreview'
import { DataTransformationPage } from './features/dataTransformation/DataTransformationPage'
import { TransformationGraphView } from './features/dataTransformation/TransformationGraphView'
import { RefreshRuns } from './features/dataTransformation/RefreshRuns'
import { RefreshSchedules } from './features/dataTransformation/RefreshSchedules'
import { TransformationMetadata } from './features/dataTransformation/TransformationMetadata'
import { RunDetail } from './features/dataTransformation/RunDetail'
import { TransformationDetail } from './features/dataTransformation/TransformationDetail'
import { ChangeTransformation, NewTransformation } from './features/dataTransformation/TransformationEditor'
import { ReferenceDataPage } from './features/referenceData/ReferenceDataPage'
import { ReferenceDetail } from './features/referenceData/ReferenceDetail'
import { PopulationDetail } from './features/semanticLayer/PopulationDetail'
import { SemanticGraphView } from './features/semanticLayer/SemanticGraph'
import { SemanticLayerPage } from './features/semanticLayer/SemanticLayerPage'
import { NewReport } from './features/reports/NewReport'
import { ReportDetail } from './features/reports/ReportDetail'
import { ReportsPage } from './features/reports/ReportsPage'
import { AgentDock } from './features/agent/AgentDock'
import { DocumentTitle } from './shell/DocumentTitle'
import { FeatureNav } from './shell/FeatureNav'
import { ForThoseWhoChange } from './shell/ForThoseWhoChange'
import { useAllowed } from './shell/session'
import { SessionGate } from './shell/SessionGate'

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      // What the server refused once it will refuse again. Only a failure to get an answer
      // at all is worth another try.
      retry: (failures, error) =>
        failures < 2 && !(error instanceof ApiError && error.status >= 400 && error.status < 500),
      staleTime: 5_000,
    },
  },
})

// Whichever request is told that the session has ended, who is signed in is asked again, and
// the gate shows what follows from the answer.
onSessionEnded(() => void queryClient.invalidateQueries({ queryKey: sessionKeys.session }))

/**
 * The shell of the application: the features on the left, and the page of the feature the
 * address names on the right, with the panel of the agent docked to it when that is open,
 * for someone the gate has let in. A new feature is an entry in
 * the list of features and a route here, and a view that the browser's tab is to name is an
 * entry in pageTitle.
 */
export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <SessionGate>
        <Shell />
      </SessionGate>
    </QueryClientProvider>
  )
}

function Shell() {
  // What a role may not do is not offered to it: the styles take away what is marked as being for another.
  const allowed = useAllowed()
  const role = `${allowed.change ? '' : ' reads-only'}${allowed.administer ? '' : ' not-administrator'}`

  return (
    <BrowserRouter>
      <DocumentTitle />
      <div className={`app${role}`}>
        <FeatureNav />
        <AgentDock>
          <main className="app-main">
            <Routes>
              <Route index element={<Navigate to="/reference-data" replace />} />
              <Route path="administration" element={<AdministrationPage />}>
                <Route index element={<Navigate to="/administration/engine" replace />} />
                <Route path="engine" element={<DatabaseSection />} />
                <Route path="environment" element={<EnvironmentSection />} />
                <Route path="users" element={<UsersSection />} />
                <Route path="secrets" element={<SecretsSection />} />
                <Route path="agents" element={<AgentsSection />} />
                {/* Connections were a section here once. They are managed on Data Sources now. */}
                <Route path="connections" element={<Navigate to="/data-sources/connections" replace />} />
              </Route>
              <Route path="data-sources" element={<DataSourcesPage />}>
                {/* The feature opens on where connections are managed, for those who are shown that. */}
                <Route index element={<DataSourcesStart />} />
                {/* The list this address once opened is now part of the tree. */}
                <Route path="sources" element={<Navigate to="/data-sources" replace />} />
                {/* Where connections are managed, which the heading at the top of the tree opens. */}
                <Route path="connections" element={<ConnectionsView />} />
                <Route path="sources/:sourceId" element={<DataSourceDetail />} />
                <Route path="sources/:sourceId/datasets/:datasetId" element={<DatasetDetail />} />
                <Route path="sources/:sourceId/relations/:schema/:name" element={<RelationPreview />} />
                <Route path="connections/this-database" element={<ThisDatabaseConnection />} />
                <Route path="connections/:connectionId" element={<ConnectionDetail />} />
                <Route path="directories/:connectionId" element={<DirectoryConnectionDetail />} />
              </Route>
              <Route path="data-transformation" element={<DataTransformationPage />}>
                {/* The feature opens on the graph: every transformation, what it reads, and how it stands. */}
                <Route index element={<Navigate to="/data-transformation/graph" replace />} />
                <Route path="schedules" element={<RefreshSchedules />} />
                <Route path="runs" element={<RefreshRuns />} />
                <Route path="graph" element={<TransformationGraphView />} />
                <Route path="metadata" element={<TransformationMetadata />} />
                <Route
                  path="new"
                  element={
                    <ForThoseWhoChange>
                      <NewTransformation />
                    </ForThoseWhoChange>
                  }
                />
                <Route path="runs/:runId" element={<RunDetail />} />
                <Route path="transformations/:id" element={<TransformationDetail />} />
                <Route
                  path="transformations/:id/change"
                  element={
                    <ForThoseWhoChange>
                      <ChangeTransformation />
                    </ForThoseWhoChange>
                  }
                />
              </Route>
              <Route path="reference-data" element={<ReferenceDataPage />}>
                <Route
                  index
                  element={
                    <EmptyState title="No reference selected">
                      Pick a reference on the left to see and change its rows, or create a new one.
                    </EmptyState>
                  }
                />
                <Route path=":id" element={<ReferenceDetail />} />
              </Route>
              <Route path="semantic-layer" element={<SemanticLayerPage />}>
                <Route index element={<SemanticGraphView />} />
                <Route path="populations/:id" element={<PopulationDetail />} />
              </Route>
              <Route path="reports" element={<ReportsPage />}>
                <Route
                  index
                  element={
                    <EmptyState title="No report selected">
                      Pick a report on the left to read it, or write a new one.
                    </EmptyState>
                  }
                />
                <Route path="new" element={<NewReport />} />
                <Route path="view/:id" element={<ReportDetail />} />
              </Route>
              <Route
                path="*"
                element={
                  <EmptyState title="There is no such page">
                    <Link to="/reference-data">Go to Reference Data</Link>
                  </EmptyState>
                }
              />
            </Routes>
          </main>
        </AgentDock>
      </div>
    </BrowserRouter>
  )
}
