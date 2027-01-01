import { api } from './client'
import type { DataKind } from './dataKinds'
import type { Preview } from './preview'

// The endpoints of the API for directories and files, with the shapes they take and return:
// connections to directories, what a directory holds, and the sources of files with their loads.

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

/** A file of a directory of a connection, as it is now. */
export interface DirectoryFile {
  name: string
  size: number
  modifiedAt: string
  /** The source whose pattern takes the file, or null when none does. */
  sourceId: string | null
}

/** What a directory of a connection holds, as it is now. */
export interface DirectoryContents {
  /** Which directory, from the connection's, with a / between the names on the way. Empty for the connection's own. */
  directory: string
  /** The directories in it, each of which can be looked into the same way. */
  directories: string[]
  files: DirectoryFile[]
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
export interface FileSourceColumn {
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

export interface FileSourceFiles {
  /** The name of its file, or a pattern for the names of its files, with * for any characters and ? for any one. */
  pattern: string
  delimiter: string
  /** Empty for none. */
  quote: string
  hasHeader: boolean
  columns: FileSourceColumn[]
  /** The folder a file is moved to once a load has copied it, under the connection's directory. Left out, it stays. */
  archive?: string
  /** The folder a file is moved to when a load rejected it for what it holds. Left out, it stays. */
  rejected?: string
}

/** The folders the files of a source are moved to. A folder that is null, or empty when it is sent, is none. */
export interface FileSourceFolders {
  archive: string | null
  rejected: string | null
}

/**
 * What a new source of files is to be: one feed, which is the files of one directory of a
 * connection that a pattern takes, read one way into one table of the source's own ID.
 */
export interface NewFileSource {
  id: string
  connectionId: string
  /** Where the files are from the connection's directory. Empty for the connection's own. */
  directory: string
  /** What the source holds and what it is for, or null for none. */
  description?: string | null
  /** Which files of the directory it reads, and how. */
  files: FileSourceFiles
}

/** What a file is to the source whose pattern takes it. */
export type DatasetFileState = 'New' | 'Loaded' | 'Changed' | 'Gone' | 'Arriving'

/** A file of a dataset: one in the directory that its pattern takes, or one a load copied. */
export interface DatasetFile {
  name: string
  state: DatasetFileState
  size: number
  modifiedAt: string
  /** How many rows the load that copied it read from it, or null when none has. */
  rows: number | null
  /** The latest load that rejected the file as it is now, with why, or null when none has. */
  rejection: { load: number; reason: string } | null
  /** Where the file is now, when a load moved it to the archive folder, from the connection's directory. */
  archivedAs: string | null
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
  columns: FileSourceColumn[]
  /** The folder a file is moved to once a load has copied it, or null when it stays where it arrived. */
  archive: string | null
  /** The folder a file is moved to when a load rejected it for what it holds, or null when it stays. */
  rejected: string | null
  /**
   * The directory the files arrive in as it is now: as the source's directory is written, with the value
   * of each environment variable it names in place of the tag. Null when that cannot be said.
   */
  directoryNow: string | null
  /** The archive folder as it is now, or null when there is none or it cannot be said. */
  archiveNow: string | null
  /** The rejected folder as it is now, or null when there is none or it cannot be said. */
  rejectedNow: string | null
  files: DatasetFile[]
  /** Why the directory could not be read, or null when it was. The files are then those the loads copied. */
  error: string | null
}

/** What a load copies: the files that are new or have changed, or every file there is in place of everything. */
export type DatasetLoadType = 'Incremental' | 'Reload'

/** Something that is wrong with a file, which keeps a load from copying it. */
export interface FileProblem {
  /** The line of the file it is on, counted from 1, or null when it is about the file as a whole. */
  line: number | null
  message: string
}

/** What reading a file whole, without loading it, came to. */
export interface FileCheck {
  name: string
  state: DatasetFileState
  size: number
  modifiedAt: string
  /** How many rows of the file read as rows of the source's table. */
  rows: number
  /** How many things are wrong with the file. Zero says a load would copy it. */
  problemCount: number
  /** What is wrong with it, in the order of its lines: the first 100 when there are more. */
  problems: FileProblem[]
}

/** One load of a dataset of files, as it was recorded. */
export interface DatasetLoad {
  number: number
  type: DatasetLoadType
  /** Incomplete: it rejected one file or more and copied the others. Failed: it copied nothing. */
  status: 'Succeeded' | 'Incomplete' | 'Failed'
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
  /** The files it rejected, each with why. A rejected file was not copied and changed nothing. */
  rejected: { name: string; reason: string }[]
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
 * ['directory-connections', id], with what one of its directories holds. What is about the files
 * and the loads of a source is under the key of the source, so that what makes that stale makes
 * these stale too.
 */
export const directoryKeys = {
  all: ['directory-connections'] as const,
  connection: (id: string) => ['directory-connections', id] as const,
  definition: (id: string) => ['directory-connections', id, 'definition'] as const,
  state: (id: string) => ['directory-connections', id, 'state'] as const,
  allowed: ['directories-allowed'] as const,
  contents: (id: string, directory: string) => ['directory-connections', id, 'contents', directory] as const,
  preview: (id: string, directory: string, name: string, request: FilePreviewRequest) =>
    ['directory-connections', id, 'contents', directory, name, request] as const,
  sourceFiles: (sourceId: string) => ['data-sources', sourceId, 'files'] as const,
  sourceLoads: (sourceId: string) => ['data-sources', sourceId, 'loads'] as const,
}

const pathOf = (id: string) => `/directory-connections/${encodeURIComponent(id)}`

const sourcePathOf = (sourceId: string) => `/data-sources/${encodeURIComponent(sourceId)}`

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

/** What a directory of a connection holds now: its directories, and its files, each with the source that reads it, when one does. */
export const getDirectoryContents = (id: string, directory: string) =>
  api.get<DirectoryContents>(`${pathOf(id)}/contents?${new URLSearchParams({ directory }).toString()}`)

/** The start of a file of a directory of a connection, read as it is said to be written. Nothing is kept. */
export const previewFile = (id: string, directory: string, name: string, request: FilePreviewRequest, limit = 50) => {
  const query = new URLSearchParams({
    directory,
    quote: request.quote,
    hasHeader: String(request.hasHeader),
    limit: String(limit),
  })
  if (request.delimiter !== '') {
    query.set('delimiter', request.delimiter)
  }

  return api.get<FilePreview>(`${pathOf(id)}/files/${encodeURIComponent(name)}/preview?${query.toString()}`)
}

/** What making a source of files would do. */
export const previewCreateFileSource = (source: NewFileSource) => api.post<Preview>('/data-sources?preview=true', source)

/** Makes a source of files, with its one table. No rows are copied: a load does that. */
export const createFileSource = (source: NewFileSource) => api.post<unknown>('/data-sources', source)

/** How the files of a source of files are read, and its files, each new, loaded, changed, or gone. */
export const getSourceFiles = (sourceId: string) => api.get<DatasetFiles>(`${sourcePathOf(sourceId)}/files`)

/** What giving a source of files its folders would do, in place of those it has. */
export const previewSetSourceFolders = (sourceId: string, folders: FileSourceFolders) =>
  api.put<Preview>(`${sourcePathOf(sourceId)}/folders?preview=true`, folders)

/** Gives a source of files the folders its files are moved to, in place of those it had. */
export const setSourceFolders = (sourceId: string, folders: FileSourceFolders) =>
  api.put<FileSourceFolders>(`${sourcePathOf(sourceId)}/folders`, folders)

/**
 * Checks the files a load of a source would copy, without loading anything: each is read whole,
 * and everything that is wrong with it is told. It is for engineers.
 */
export const checkSourceFiles = (sourceId: string, type: DatasetLoadType = 'Incremental') =>
  api.get<FileCheck[]>(`${sourcePathOf(sourceId)}/files/check?type=${type}`)

/** The loads of a source of files, the latest first. */
export const getSourceLoads = (sourceId: string) => api.get<DatasetLoad[]>(`${sourcePathOf(sourceId)}/loads`)

/**
 * Loads a source of files from its files, and answers when the load has ended, with the load
 * as it was recorded. One that failed is answered the same way, and says why.
 */
export const startSourceLoad = (sourceId: string, type: DatasetLoadType, why = '') =>
  api.post<DatasetLoad>(`${sourcePathOf(sourceId)}/loads`, {
    type,
    comment: why.trim() === '' ? undefined : why,
  })
