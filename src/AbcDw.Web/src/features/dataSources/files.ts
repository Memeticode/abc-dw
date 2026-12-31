import { formatMoment } from '../referenceData/values'

// What the pages about files share: how files are grouped before a source is made of them, and
// how a size and a moment are written.

/** Files that one pattern takes: a single file under its own name, or several whose names differ only in their digits. */
export interface FileGroup {
  /** The name of the one file, or the pattern that takes them all, with * where their digits are. */
  pattern: string
  /** The names of the files, in order. */
  files: string[]
}

/**
 * Groups files whose names differ only in their digits, as the files of one export do from
 * day to day: `orders_01.csv` and `orders_02.csv` are `orders_*.csv`. Digits that are parted by
 * a hyphen, an underscore, or a dot are one date or number, so `orders_2026-12-28.csv` is
 * `orders_*.csv` too, and not `orders_*-*-*.csv`. A file that shares its shape with no other
 * stays itself, under its own name.
 */
export function fileGroups(names: string[]): FileGroup[] {
  const byShape = new Map<string, string[]>()
  for (const name of [...names].sort()) {
    const shape = name.replace(/\d+(?:[-_.]\d+)*/g, '*')
    byShape.set(shape, [...(byShape.get(shape) ?? []), name])
  }

  return [...byShape].map(([shape, files]) => (files.length > 1 ? { pattern: shape, files } : { pattern: files[0], files }))
}

/** The ID a source of files is proposed with: what its pattern has before its first dot, in lower case, without what is no letter or digit. */
export function sourceIdOf(pattern: string): string {
  const stem = pattern.split('.')[0].toLowerCase()
  const id = stem
    .replace(/[^a-z0-9]+/g, '_')
    .replace(/^_+|_+$/g, '')
  return /^[0-9]/.test(id) ? `_${id}` : id
}

/** How many bytes a file holds, as a person reads it. */
export function sizeText(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes.toLocaleString()} B`
  }

  const units = ['KB', 'MB', 'GB', 'TB']
  let size = bytes / 1024
  let unit = 0
  while (size >= 1024 && unit < units.length - 1) {
    size /= 1024
    unit++
  }

  return `${size.toLocaleString(undefined, { maximumFractionDigits: size < 10 ? 1 : 0 })} ${units[unit]}`
}

/** A count with its noun, in the singular for one. */
export const counted = (count: number, one: string, many = `${one}s`) =>
  `${count.toLocaleString()} ${count === 1 ? one : many}`

export { formatMoment }
