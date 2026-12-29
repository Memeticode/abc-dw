import type { ValueForm, ValueKind } from '../../api/semantic'

// How the pages of the semantic layer say a kind of value and the forms values are held in,
// and where each population has its page.

export const semanticPath = '/semantic-layer'
/** The page of a population, which its plural ID addresses. */
export const populationPath = (pluralId: string) => `${semanticPath}/populations/${encodeURIComponent(pluralId)}`

/**
 * The ID a name suggests: its letters and digits in lower case, with an underscore wherever
 * something else stands between them, such as `sales_order` for Sales Order. Nothing for a
 * name with no letter or digit in it.
 */
export function idFrom(name: string): string {
  const plain = name
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '_')
    .replace(/^_+|_+$/g, '')
  // An ID starts with a letter or an underscore.
  return (/^[0-9]/.test(plain) ? `_${plain}` : plain).slice(0, 100)
}

/** The kinds of value, in the order they are offered. */
export const valueKinds: ValueKind[] = ['text', 'integer', 'number', 'boolean', 'date', 'dateTime', 'json']

const kindWords: Record<ValueKind, string> = {
  text: 'Text',
  integer: 'Integer',
  number: 'Number',
  boolean: 'Boolean',
  date: 'Date',
  dateTime: 'Date and time',
  json: 'JSON',
}

export const kindWord = (kind: ValueKind) => kindWords[kind]

/** The forms values are held in, as one word: nothing for one value, or the forms with commas between them. */
export const formsKey = (forms: readonly ValueForm[]) => forms.join(',')

export const formsOf = (key: string): ValueForm[] => (key === '' ? [] : (key.split(',') as ValueForm[]))

/** The forms that are offered. One that a definition has and that is not here is offered beside them. */
export const offeredForms = ['', 'list', 'map', 'list,list', 'list,map', 'map,list', 'map,map']

/**
 * The forms in words, outermost first: nothing held together is `One`, and a list of lists
 * `List of lists`.
 */
export function formsWord(forms: readonly ValueForm[]): string {
  if (forms.length === 0) return 'One'
  const words = forms.map((form, index) => (index === 0 ? form : `${form}s`)).join(' of ')
  return words[0].toUpperCase() + words.slice(1)
}

/** Something held in forms, in words: `Customer`, or `List of Customer`. */
export function heldWord(what: string, forms: readonly ValueForm[]): string {
  return forms.length === 0 ? what : `${formsWord(forms)} of ${what}`
}

/** A kind held in forms, in words: `Number`, or `List of lists of number`. */
export const kindHeldWord = (kind: ValueKind, forms: readonly ValueForm[]) =>
  heldWord(forms.length === 0 || kind === 'json' ? kindWord(kind) : kindWord(kind).toLowerCase(), forms)
