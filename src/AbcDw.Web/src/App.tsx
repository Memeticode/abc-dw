import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { BrowserRouter, Link, Navigate, Route, Routes } from 'react-router'
import { ApiError } from './api/client'
import { EmptyState } from './components/Feedback'
import { AdministrationPage } from './features/administration/AdministrationPage'
import { ConnectionDetail, ThisDatabaseConnection } from './features/dataSources/ConnectionDetail'
import { DataSourceDetail } from './features/dataSources/DataSourceDetail'
import { DataSourcesHome, DataSourcesPage } from './features/dataSources/DataSourcesPage'
import { DatasetDetail } from './features/dataSources/DatasetDetail'
import { RelationPreview } from './features/dataSources/RelationPreview'
import { DataTransformationPage } from './features/dataTransformation/DataTransformationPage'
import { TransformationGraphView } from './features/dataTransformation/TransformationGraphView'
import { RefreshRuns } from './features/dataTransformation/RefreshRuns'
import { RunDetail } from './features/dataTransformation/RunDetail'
import { TransformationDetail } from './features/dataTransformation/TransformationDetail'
import { ChangeTransformation, NewTransformation } from './features/dataTransformation/TransformationEditor'
import { ObjectDetail } from './features/ontology/ObjectDetail'
import { ChangeObject, NewObject } from './features/ontology/ObjectEditor'
import { OntologyDomains } from './features/ontology/OntologyDomains'
import { OntologyGraphView } from './features/ontology/OntologyGraphView'
import { OntologyHome } from './features/ontology/OntologyHome'
import { OntologyPage } from './features/ontology/OntologyPage'
import { ReferenceDataPage } from './features/referenceData/ReferenceDataPage'
import { ReferenceDetail } from './features/referenceData/ReferenceDetail'
import { DocumentTitle } from './shell/DocumentTitle'
import { FeatureNav } from './shell/FeatureNav'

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

/**
 * The shell of the application: the features on the left, and the page of the feature the
 * address names on the right. A new feature is an entry in the list of features and a route
 * here, and a view that the browser's tab is to name is an entry in pageTitle.
 */
export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <BrowserRouter>
        <DocumentTitle />
        <div className="app">
          <FeatureNav />
          <main className="app-main">
            <Routes>
              <Route index element={<Navigate to="/reference-data" replace />} />
              <Route path="administration" element={<AdministrationPage />} />
              <Route path="ontology" element={<OntologyPage />}>
                <Route index element={<OntologyHome />} />
                <Route path="graph" element={<OntologyGraphView />} />
                <Route path="domains" element={<OntologyDomains />} />
                <Route path="new/:kind" element={<NewObject />} />
                <Route path="objects/:id" element={<ObjectDetail />} />
                <Route path="objects/:id/change" element={<ChangeObject />} />
              </Route>
              <Route path="data-sources" element={<DataSourcesPage />}>
                <Route index element={<DataSourcesHome />} />
                {/* The two lists these addresses once opened are now one tree. */}
                <Route path="sources" element={<Navigate to="/data-sources" replace />} />
                <Route path="connections" element={<Navigate to="/data-sources" replace />} />
                <Route path="sources/:sourceId" element={<DataSourceDetail />} />
                <Route path="sources/:sourceId/datasets/:datasetId" element={<DatasetDetail />} />
                <Route path="sources/:sourceId/relations/:schema/:name" element={<RelationPreview />} />
                <Route path="connections/this-database" element={<ThisDatabaseConnection />} />
                <Route path="connections/:connectionId" element={<ConnectionDetail />} />
              </Route>
              <Route path="data-transformation" element={<DataTransformationPage />}>
                <Route index element={<RefreshRuns />} />
                <Route path="graph" element={<TransformationGraphView />} />
                <Route path="new" element={<NewTransformation />} />
                <Route path="runs/:runId" element={<RunDetail />} />
                <Route path="transformations/:id" element={<TransformationDetail />} />
                <Route path="transformations/:id/change" element={<ChangeTransformation />} />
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
        </div>
      </BrowserRouter>
    </QueryClientProvider>
  )
}
