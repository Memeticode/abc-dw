import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import {
  administrationKeys,
  environmentColors,
  getEnvironment,
  maxEnvironmentNameLength,
  maxEnvironmentTagLength,
  setEnvironment,
  type Environment,
  type EnvironmentColor,
  type EnvironmentSettings,
} from '../../api/administration'
import { isNotSetUp } from '../../api/client'
import { ErrorNote, Loading } from '../../components/Feedback'
import { Brand } from '../../shell/Brand'
import { applicationName, colorClassOf } from '../../shell/environment'
import { useAllowed } from '../../shell/session'
import { formatMoment } from '../referenceData/values'

/** What is typed for a name or a tag as it is kept: without the spaces around it, and null when nothing is left. */
const textToKeep = (text: string) => (text.trim() === '' ? null : text.trim())

/**
 * What this deployment calls itself: a name, an environment tag, and a colour, each of them
 * optional, which the button at the top of the navigation shows. It is read here, changed
 * here, and kept in the database, so it needs the database to be set up.
 */
export function EnvironmentCard() {
  const environment = useQuery({ queryKey: administrationKeys.environment, queryFn: getEnvironment })

  if (environment.isPending) {
    return <Loading />
  }

  if (environment.isError) {
    return isNotSetUp(environment.error) ? (
      <div className="note" role="status">
        <p>
          The environment is kept in the database, which is not set up yet. Set it up under{' '}
          <Link to="/administration/engine">Engine</Link>, and it can be given a name, a tag, and a
          color here.
        </p>
      </div>
    ) : (
      <ErrorNote error={environment.error} onRetry={() => environment.refetch()} />
    )
  }

  // The form begins again from what is kept whenever that changes, here or by someone else.
  return <EnvironmentForm key={environment.data.changedAt ?? 'never'} kept={environment.data} />
}

/**
 * The form for the environment, with a picture of the button it changes as it will look.
 * Nothing is kept until it is saved, and then all of it is: what was emptied is taken away.
 */
function EnvironmentForm({ kept }: { kept: Environment }) {
  const queryClient = useQueryClient()
  const allowed = useAllowed()
  const formId = useId()
  const [name, setName] = useState(kept.name ?? '')
  const [tag, setTag] = useState(kept.tag ?? '')
  const [showsTag, setShowsTag] = useState(kept.showsTag)
  const [color, setColor] = useState<EnvironmentColor | null>(kept.color)

  const asked: EnvironmentSettings = { name: textToKeep(name), tag: textToKeep(tag), color, showsTag }
  const differs =
    asked.name !== kept.name || asked.tag !== kept.tag || asked.color !== kept.color || asked.showsTag !== kept.showsTag

  const save = useMutation({
    mutationFn: () => setEnvironment(asked),
    // The navigation and the title of the tab read the same answer, so they follow at once.
    onSuccess: (saved) => queryClient.setQueryData(administrationKeys.environment, saved),
  })

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (differs) {
      save.mutate()
    }
  }

  const revert = () => {
    setName(kept.name ?? '')
    setTag(kept.tag ?? '')
    setShowsTag(kept.showsTag)
    setColor(kept.color)
    save.reset()
  }

  return (
    <form className="panel environment-card" onSubmit={submit} noValidate>
      {/* Someone who is not an administrator reads what is kept: nothing in the form can be changed. */}
      <fieldset className="bare" disabled={!allowed.administer}>
        <div className="environment-fields">
          <div className="field">
            <label htmlFor={`${formId}-name`}>
              <span>Name</span>
              <span className="field-kind">Optional</span>
            </label>
            <input
              id={`${formId}-name`}
              type="text"
              value={name}
              maxLength={maxEnvironmentNameLength}
              placeholder={applicationName}
              autoComplete="off"
              aria-describedby={`${formId}-name-hint`}
              onChange={(event) => setName(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-name-hint`}>
              What this deployment is called, such as Marketing DW. It is shown in place of {applicationName}.
            </p>
          </div>

          <div className="field">
            <label htmlFor={`${formId}-tag`}>
              <span>Environment tag</span>
              <span className="field-kind">Optional</span>
            </label>
            <input
              id={`${formId}-tag`}
              type="text"
              className="environment-tag"
              value={tag}
              maxLength={maxEnvironmentTagLength}
              placeholder="dev"
              autoComplete="off"
              spellCheck={false}
              aria-describedby={`${formId}-tag-hint`}
              onChange={(event) => setTag(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-tag-hint`}>
              Which environment it is, in a word, such as dev, staging, or production.
            </p>
            <label className="check-field environment-shows-tag" htmlFor={`${formId}-shows-tag`}>
              <input
                id={`${formId}-shows-tag`}
                type="checkbox"
                checked={showsTag}
                onChange={(event) => setShowsTag(event.target.checked)}
              />
              <span>Show the tag under the name</span>
            </label>
          </div>

          <div className="field">
            <span className="field-label" id={`${formId}-color`}>
              <span>Environment color</span>
              <span className="field-kind">{color ?? 'None'}</span>
            </span>
            <div className="swatches" role="radiogroup" aria-labelledby={`${formId}-color`}>
              <label className="swatch none" title="None">
                <input
                  type="radio"
                  name={`${formId}-color`}
                  aria-label="None"
                  checked={color === null}
                  onChange={() => setColor(null)}
                />
                <span aria-hidden="true" />
              </label>
              {environmentColors.map((each) => (
                <label key={each} className={`swatch env-${each.toLowerCase()}`} title={each}>
                  <input
                    type="radio"
                    name={`${formId}-color`}
                    aria-label={each}
                    checked={color === each}
                    onChange={() => setColor(each)}
                  />
                  <span aria-hidden="true" />
                </label>
              ))}
            </div>
          </div>
        </div>

        <div className="environment-preview">
          <span className="field-label">Preview</span>
          {/* The button at the top of the navigation as it will look, on what it stands on there. */}
          <div className="environment-preview-nav" aria-label="The button at the top of the navigation, as it will look">
            <div className={`brand${colorClassOf(asked)}`}>
              <Brand environment={asked} />
            </div>
          </div>
          <p className="field-hint">The same is said at the end of the title of the browser's tab.</p>
        </div>

        {save.isError && <ErrorNote error={save.error} />}

        <footer className="environment-actions">
          <button type="submit" className="button primary for-administrator" disabled={!differs || save.isPending}>
            {save.isPending ? 'Saving…' : 'Save'}
          </button>
          <button type="button" className="button for-administrator" disabled={!differs || save.isPending} onClick={revert}>
            Discard changes
          </button>
          {kept.changedAt !== null && (
            <span className="muted">
              Last changed {formatMoment(kept.changedAt)} by {kept.changedBy ?? 'someone unknown'}
            </span>
          )}
        </footer>
      </fieldset>
    </form>
  )
}
