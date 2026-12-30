import { api } from './client'
import type { DataKind } from './dataKinds'
import type { Preview } from './preview'

// The endpoints of the API for directories and files, with the shapes they take and return:
// connections to directories, the files of a source that is a directory, and datasets of files.

/** A connection to a directory as it was recorded. It has no login and no password. */
export interface DirectoryConnection {
  id: string
  /** The directory it goes to, as a whole path on the host. */
  path: string
}

/** What the directory of a connection looks like at the moment it was asked. */
export interface DirectoryConnectionState {
  reached: boolean
  /** Why the directory was not read, or null when it was. */
  error: string | null
  /** The directories in it, each of which can be the directory of a source, by name in order. */
  directories: string[]
  /** How many files the directory itself holds. */
  files: number
}

/** Whether this deployment limits which directories of the host a connection can be made to, and to which. */
export interface AllowedDirectories {
  /** The host's setting that sets the limit. */
  setting: string
  /** Whether there is a limit. Without one, any directory but the host's own folders can be connected to. */
  limited: boolean
  /** The directories of the limit, each as a whole path. Empty when there is no limit. */
  directories: string[]
}

/** A file of the directory of a source, as it is now. */
export interface SourceFile {
  name: string
  size: number
  modifiedAt: string
  /** The dataset whose pattern takes the file, or null when none does. */
  datasetId: string | null
}

/** A column of a file as its start shows it. */
export interface FilePreviewColumn {
  /** Its place in a row, counted from 1. */
  position: number
  /** What the first line calls it, or null when the first line names no columns. */
  header: string | null
  /** The name it could have in a dataset. */
  name: string
  /** The kind of value every cell of it among the first rows can be read as: a proposal. */
  dataKind: DataKind
}

/** The start of a file, read as delimited text, for someone who is about to register it. */
export interface FilePreview {
  name: string
  /** The character between the cells of a row: the one that was said, or the one that was found. */
  delimiter: string
  quote: string | null
  hasHeader: boolean
  columns: FilePreviewColumn[]
  /** The first rows, each with a cell for each column as the file writes it, or null where a cell holds nothing. */
  rows: (string | null)[][]
  hasMoreRows: boolean
  /** What is wrong with the start of the file as it is written, each with its line. */
  problems: string[]
}

/** How the start of a file is to be read. */
export interface FilePreviewRequest {
  /** The character between the cells of a row, or empty to find it from the first line. */
  delimiter: string
  /** The character a cell is put in to hold what it otherwise could not, or empty for none. */
  quote: string
  hasHeader: boolean
}

/** A column of a dataset of files, and where it is found in a file. */
export interface FileDatasetColumn {
  name: string
  dataKind: DataKind
  isNullable: boolean
  maxLength?: number | null
  precision?: number | null
  scale?: number | null
  /** The name the first line of a file gives the column, for a dataset whose files name their columns. */
  header?: string | null
  /** The place of the column in a row, counted from 1, for a dataset whose files do not. */
  position?: number | null
}

export interface RegisterFileDatasetRequest {
  id: string
  /** The name of its file, or a pattern for the names of its files, with * for any characters and ? for any one. */
  pattern: string
  delimiter: string
  /** Empty for none. */
  quote: string
  hasHeader: boolean
  columns: FileDatasetColumn[]
  description?: string | null
}

/** What a file is to the dataset whose pattern takes it. */
export type DatasetFileState = 'New' | 'Loaded' | 'Changed' | 'Gone'

/** A file of a dataset: one in the directory that its pattern takes, or one a load copied. */
export interface DatasetFile {
  name: string
  state: DatasetFileState
  size: number
  modifiedAt: string
  /** How many rows the load that copied it read from it, or null when none has. */
  rows: number | null
  loadedAt: string | null
  /** The number of the load that copied it, or null when none has. */
  load: number | null
}

/** How the files of a dataset are read, and its files as they are now. */
export interface DatasetFiles {
  pattern: string
  delimiter: string
  quote: string | null
  hasHeader: boolean
  columns: FileDatasetColumn[]
  files: DatasetFile[]
  /** Why the directory could not be read, or null when it was. The files are then those the loads copied. */
  error: string | null
}

/** What a load copies: the files that are new or have changed, or every file there is in place of everything. */
export type DatasetLoadType = 'Incremental' | 'Reload'

/** One load of a dataset of files, as it was recorded. */
export interface DatasetLoad {
  number: number
  type: DatasetLoadType
  status: 'Succeeded' | 'Failed'
  startedAt: string
  endedAt: string
  filesLoaded: number
  filesRemoved: number
  rowsAdded: number
  rowsRemoved: number
  /** Why it failed, with the file and the line where it is about one, or null when it did not. */
  error: string | null
  startedBy: string | null
  comment: string | null
}

/** What each delimiter a form offers is called. */
export const delimiterLabels: Record<string, string> = {
  ',': 'Comma',
  ';': 'Semicolon',
  '\t': 'Tab',
  '|': 'Bar',
}

/** A delimiter as it is written on the page: by its name where it has one. */
export const delimiterText = (delimiter: string) => delimiterLabels[delimiter]?.toLowerCase() ?? `“${delimiter}”`

/**
 * Whether a pattern takes a file of the name, as the server tells it: * stands for any
 * characters, ? for any one, and capitals do not count.
 */
export function patternTakes(pattern: string, fileName: string): boolean {
  const written = pattern
    .replace(/[.+^${}()|[\]\\]/g, '\\$&')
    .replace(/\*/g, '.*')
    .replace(/\?/g, '.')
  return new RegExp(`^${written}$`, 'i').test(fileName)
}

/**
 * The keys under which answers are cached. Everything about one connection is under
 * ['directory-connections', id]. What is about the files of a source or of a dataset is under
 * the keys of the source and the dataset, so that what makes those stale makes these stale too.
 */
export const directoryKeys = {
  all: ['directory-connections'] as const,
  connection: (id: string) => ['directory-connections', id] as const,
  definition: (id: string) => ['directory-connections', id, 'definition'] as const,
  state: (id: string) => ['directory-connections', id, 'state'] as const,
  allowed: ['directories-allowed'] as const,
  files: (sourceId: string) => ['data-sources', sourceId, 'files'] as const,
  preview: (sourceId: string, name: string, request: FilePreviewRequest) =>
    ['data-sources', sourceId, 'files', name, request] as const,
  datasetFiles: (sourceId: string, datasetId: string) => ['data-sources', sourceId, 'datasets', datasetId, 'files'] as const,
  datasetLoads: (sourceId: string, datasetId: string) => ['data-sources', sourceId, 'datasets', datasetId, 'loads'] as const,
}

const pathOf = (id: string) => `/directory-connections/${encodeURIComponent(id)}`

const sourcePathOf = (sourceId: string) => `/data-sources/${encodeURIComponent(sourceId)}`

const datasetPathOf = (sourceId: string, datasetId: string) =>
  `${sourcePathOf(sourceId)}/datasets/${encodeURIComponent(datasetId)}`

export const getAllowedDirectories = () => api.get<AllowedDirectories>('/administration/directories')

export const listDirectoryConnections = () => api.get<DirectoryConnection[]>('/directory-connections')

export const getDirectoryConnection = (id: string) => api.get<DirectoryConnection>(pathOf(id))

export const getDirectoryConnectionState = (id: string) => api.get<DirectoryConnectionState>(`${pathOf(id)}/state`)

/** Looks into the directory a connection would go to, without making it. Nothing is kept. */
export const testDirectoryConnection = (path: string) =>
  api.post<DirectoryConnectionState>('/directory-connections?test=true', { path })

export const previewCreateDirectoryConnection = (id: string, path: string) =>
  api.post<Preview>('/directory-connections?preview=true', { id, path })

export const createDirectoryConnection = (id: string, path: string) =>
  api.post<DirectoryConnection>('/directory-connections', { id, path })

export const previewChangeDirectoryConnection = (id: string, path: string) =>
  api.put<Preview>(`${pathOf(id)}?preview=true`, { path })

export const changeDirectoryConnection = (id: string, path: string) => api.put<DirectoryConnection>(pathOf(id), { path })

export const previewDropDirectoryConnection = (id: string) => api.delete<Preview>(`${pathOf(id)}?preview=true`)

export const dropDirectoryConnection = (id: string) => api.delete<void>(pathOf(id))

/** The files the directory of a source holds now, each with the dataset that takes it, when one does. */
export const listSourceFiles = (sourceId: string) => api.get<SourceFile[]>(`${sourcePathOf(sourceId)}/files`)

/** The start of a file of a source's directory, read as it is said to be written. Nothing is kept. */
export const previewFile = (sourceId: string, name: string, request: FilePreviewRequest, limit = 50) => {
  const query = new URLSearchParams({ quote: request.quote, hasHeader: String(request.hasHeader), limit: String(limit) })
  if (request.delimiter !== '') {
    query.set('delimiter', request.delimiter)
  }

  return api.get<FilePreview>(`${sourcePathOf(sourceId)}/files/${encodeURIComponent(name)}/preview?${query.toString()}`)
}

export const previewRegisterFileDataset = (sourceId: string, request: RegisterFileDatasetRequest) =>
  api.post<Preview>(`${sourcePathOf(sourceId)}/file-datasets?preview=true`, request)

export const registerFileDataset = (sourceId: string, request: RegisterFileDatasetRequest) =>
  api.post<DatasetFiles>(`${sourcePathOf(sourceId)}/file-datasets`, request)

/** How the files of a dataset are read, and its files, each new, loaded, changed, or gone. */
export const getDatasetFiles = (sourceId: string, datasetId: string) =>
  api.get<DatasetFiles>(`${datasetPathOf(sourceId, datasetId)}/files`)

/** The loads of a dataset, the latest first. */
export const getDatasetLoads = (sourceId: string, datasetId: string) =>
  api.get<DatasetLoad[]>(`${datasetPathOf(sourceId, datasetId)}/loads`)

/**
 * Loads a dataset from its files, and answers when the load has ended, with the load as it
 * was recorded. One that failed is answered the same way, and says why.
 */
export const startDatasetLoad = (sourceId: string, datasetId: string, type: DatasetLoadType, why = '') =>
  api.post<DatasetLoad>(`${datasetPathOf(sourceId, datasetId)}/loads`, {
    type,
    comment: why.trim() === '' ? undefined : why,
  })
