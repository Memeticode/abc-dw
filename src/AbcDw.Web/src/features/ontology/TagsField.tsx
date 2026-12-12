import { useId, useState } from 'react'
import { CloseIcon } from '../../components/icons'
import { isTag } from './ontologyText'

interface TagsFieldProps {
  /** The id of the field that adds a tag, which its label names it by. */
  id: string
  tags: readonly string[]
  onChange: (tags: string[]) => void
  /** The tags other objects have, which are offered while typing, so that one word is not written two ways. */
  known: readonly string[]
}

/**
 * The tags of an object: the ones it has, each with a way to take it off, and a field that
 * adds one more with Enter, a comma, or the button. A tag is a plain word of the object's own,
 * so one that no other object has is as good as one that many have. A word that is not
 * written as a tag is not put right: the field says what is wrong with it.
 */
export function TagsField({ id, tags, onChange, known }: TagsFieldProps) {
  const listId = useId()
  const [typed, setTyped] = useState('')
  const word = typed.trim()
  const refusal =
    word === ''
      ? null
      : !isTag(word)
        ? 'A tag is lower-case words of letters and digits, joined by single hyphens, such as master-data.'
        : tags.includes(word)
          ? 'It has that tag already.'
          : null

  const add = () => {
    if (word === '' || refusal !== null) return
    onChange([...tags, word])
    setTyped('')
  }

  return (
    <div className="many-picker">
      {tags.length > 0 && (
        <ul className="chips" aria-label="Tags it has">
          {tags.map((tag) => (
            <li key={tag} className="chip">
              <span className="mono">{tag}</span>
              <button type="button" aria-label={`Take off ${tag}`} onClick={() => onChange(tags.filter((each) => each !== tag))}>
                <CloseIcon />
              </button>
            </li>
          ))}
        </ul>
      )}
      <div className="add-row">
        <input
          id={id}
          type="text"
          className="mono"
          list={listId}
          value={typed}
          autoComplete="off"
          spellCheck={false}
          placeholder="Add a tag"
          aria-invalid={refusal !== null}
          aria-describedby={refusal === null ? undefined : `${id}-refusal`}
          onChange={(event) => setTyped(event.target.value)}
          onKeyDown={(event) => {
            // Enter adds the tag here. It does not send the form the field is in.
            if (event.key === 'Enter' || event.key === ',') {
              event.preventDefault()
              add()
            }
          }}
          // A tag that was typed and not added yet is added on the way out, so it is not lost unseen.
          onBlur={add}
        />
        <button type="button" className="button small" disabled={word === '' || refusal !== null} onClick={add}>
          Add
        </button>
        <datalist id={listId}>
          {known
            .filter((each) => !tags.includes(each))
            .map((each) => (
              <option key={each} value={each} />
            ))}
        </datalist>
      </div>
      {refusal !== null && (
        <p className="field-error" id={`${id}-refusal`}>
          {refusal}
        </p>
      )}
    </div>
  )
}
