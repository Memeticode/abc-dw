import { useSyncExternalStore } from 'react'

// What a person has written of a report and not saved. It is kept here, apart from the pages
// that show it, for as long as the browser tab is open: opening another report, another tab
// of the same one, or another part of the application loses nothing. Nothing of it is kept
// once the tab is closed, which the browser asks about first.

/** What was written of one report and is not saved. */
export interface ReportDraft {
  /** What is written, as it is, whether or not it can be read as a report. */
  text: string
  /**
   * The revision of the report it was written from, or null for a report that is to be new.
   * It stays what it was when the report is saved again by someone else: what is written
   * here was not written from theirs, and is refused when it is saved.
   */
  basedOn: number | null
}

/** The draft of a report that is to be new is kept under this, which no report can be called. */
const unsavedNew = ''

let drafts: ReadonlyMap<string, ReportDraft> = new Map()
const listeners = new Set<() => void>()

/** Asks before the tab is closed or read again, which would lose what is written. */
const ask = (event: BeforeUnloadEvent) => event.preventDefault()

function set(next: ReadonlyMap<string, ReportDraft>) {
  if (next.size > 0 && drafts.size === 0) window.addEventListener('beforeunload', ask)
  if (next.size === 0 && drafts.size > 0) window.removeEventListener('beforeunload', ask)
  drafts = next
  listeners.forEach((listener) => listener())
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => void listeners.delete(listener)
}

/** Keeps what is written of a report, or of the new one for null, in place of what was kept of it. */
export function keepDraft(id: string | null, draft: ReportDraft) {
  set(new Map(drafts).set(id ?? unsavedNew, draft))
}

/** Forgets what was written of a report: once it is saved, or when the person says so. */
export function discardDraft(id: string | null) {
  if (!drafts.has(id ?? unsavedNew)) return
  const next = new Map(drafts)
  next.delete(id ?? unsavedNew)
  set(next)
}

/** Forgets everything that was written, so that nothing of one person is there for the next to sign in. */
export function discardAllDrafts() {
  if (drafts.size > 0) set(new Map())
}

/** What is written of a report and not saved, or of the new one for null. Undefined when nothing is. */
export const useReportDraft = (id: string | null) => useSyncExternalStore(subscribe, () => drafts.get(id ?? unsavedNew))

/** Tells whether something is written of a report and not saved, or of the new one for null. */
export function useIsDrafted(): (id: string | null) => boolean {
  const all = useSyncExternalStore(subscribe, () => drafts)
  return (id) => all.has(id ?? unsavedNew)
}
