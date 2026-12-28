import { api } from './client'
import type { Preview } from './preview'

// The endpoints for the tags transformations can be marked with, with the shapes they return.

/** The colours a tag can be shown in, in the order they are offered. */
export const tagColors = ['Red', 'Orange', 'Yellow', 'Green', 'Teal', 'Blue', 'Purple', 'Pink', 'Gray'] as const

/** A colour a tag can be shown in, by its name. What shade it is shown in is for the styles to say. */
export type TagColor = (typeof tagColors)[number]

/** The longest name a tag can have. */
export const maxTagNameLength = 40

/** The longest description a tag can have. */
export const maxTagDescriptionLength = 1000

/** A tag transformations can be marked with. */
export interface TransformationTag {
  /** The number that stands for the tag, which it keeps when it is given another name. */
  id: number
  name: string
  /** What the tag means, or null when that was not said. */
  description: string | null
  color: TagColor | null
  /** When it was last saved: created, or changed. */
  changedAt: string | null
  /** Who saved it last, when that is known. */
  changedBy: string | null
  /** How many transformations are marked with it. */
  transformationCount: number
}

/** A tag as the form holds it, which creating one and changing one both send whole. */
export interface TransformationTagDraft {
  name: string
  description: string | null
  color: TagColor | null
}

export const transformationTagKeys = {
  all: ['transformation-tags'] as const,
}

const path = (id: number) => `/transformation-tags/${id}`

/** Lists the tags, in order of their names. */
export const listTransformationTags = () => api.get<TransformationTag[]>('/transformation-tags')

/** Creates a tag, which is answered with under the number it was given. */
export const createTransformationTag = (draft: TransformationTagDraft) =>
  api.post<TransformationTag>('/transformation-tags', draft)

/** Changes a tag: it becomes what is given, whole, and stays the same tag under another name. */
export const changeTransformationTag = (id: number, draft: TransformationTagDraft) =>
  api.put<TransformationTag>(path(id), draft)

export const previewDeleteTransformationTag = (id: number) => api.delete<Preview>(`${path(id)}?preview=true`)

/** Deletes a tag, and takes it from the transformations that are marked with it. */
export const deleteTransformationTag = (id: number) => api.delete<void>(path(id))
