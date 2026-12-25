import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import {
  administrationKeys,
  getAgent,
  getSecrets,
  maxAgentModelLength,
  maxAgentModels,
  mostAgentRounds,
  previewSetAgent,
  setAgent,
  tryAgent,
  type Agent,
  type AgentProviderKind,
  type AgentSettings,
  type AgentTrialRequest,
} from '../../api/administration'
import { agentKeys } from '../../api/agent'
import { isNotSetUp } from '../../api/client'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { useAllowed } from '../../shell/session'
import { formatMoment } from '../referenceData/values'

/** What a provider is called where it is allowed, and whose it is. */
const providerNames: Record<AgentProviderKind, string> = { Claude: 'Claude, by Anthropic', OpenAI: 'OpenAI' }

/** Who a provider is, in a word, for a sentence that names who is asked. */
const providerCompanies: Record<AgentProviderKind, string> = { Claude: 'Anthropic', OpenAI: 'OpenAI' }

/** A model as the form holds it: what is typed of its name, and the number that tells its row from the others of its provider. */
interface ModelDraft {
  row: number
  name: string
}

/** A provider as the form holds it: whether it is allowed, and what is said of its key and its models. */
interface ProviderDraft {
  kind: AgentProviderKind
  isAllowed: boolean
  secret: string
  models: ModelDraft[]
}

/** The row of the model that is the default. */
interface DefaultDraft {
  kind: AgentProviderKind
  row: number
}

/** The providers of the form: those that are kept, in the order they are kept, and then the others the host can ask. */
const draftsOf = (kept: Agent): ProviderDraft[] => [
  ...kept.providers.map((each) => ({
    kind: each.kind,
    isAllowed: true,
    secret: each.secret ?? '',
    models: each.models.map((name, at) => ({ row: at + 1, name })),
  })),
  ...kept.available
    .filter((each) => !kept.providers.some((allowed) => allowed.kind === each.kind))
    .map((each) => ({ kind: each.kind, isAllowed: false, secret: '', models: [] })),
]

/** The row of the default model that is kept. */
const defaultOf = (kept: Agent): DefaultDraft | null => {
  const choice = kept.default
  if (choice === null) {
    return null
  }

  const at = kept.providers.find((each) => each.kind === choice.provider)?.models.indexOf(choice.model) ?? -1
  return at < 0 ? null : { kind: choice.provider, row: at + 1 }
}

/** What the settings say, without who gave them and when, written the same way whichever of the two it is read from. */
const saidBy = ({ isEnabled, providers, default: choice, maxRounds, allowsAuto }: AgentSettings) =>
  JSON.stringify([
    isEnabled,
    providers.map((each) => [each.kind, each.secret, each.models]),
    choice === null ? null : [choice.provider, choice.model],
    maxRounds,
    allowsAuto,
  ])

/** Whether what is typed is the name of a model: something, with no blank in it. */
const isAName = (typed: string) => typed.trim() !== '' && !/\s/.test(typed.trim())

/**
 * Whether this deployment offers its users an agent, and who may answer for it: the providers
 * it allows, each with the secret that holds its key and its models, the model that is the
 * default, and how often an answer may use its tools. It is read here, changed here, and kept
 * in the database, so it needs the database to be set up. No key is typed here: it is kept
 * under Secrets and named.
 */
export function AgentCard() {
  const agent = useQuery({ queryKey: administrationKeys.agent, queryFn: getAgent })

  if (agent.isPending) {
    return <Loading />
  }

  if (agent.isError) {
    return isNotSetUp(agent.error) ? (
      <div className="note" role="status">
        <p>
          The settings of the agent are kept in the database, which is not set up for them yet. Set it up under{' '}
          <Link to="/administration/engine">Engine</Link>, and an agent can be offered here.
        </p>
      </div>
    ) : (
      <ErrorNote error={agent.error} onRetry={() => agent.refetch()} />
    )
  }

  // The form begins again from what is kept whenever that changes, here or by someone else.
  return <AgentForm key={agent.data.changedAt ?? 'never'} kept={agent.data} />
}

/**
 * The form for the agent's settings. What holds for the agent whoever answers is said first, in
 * one place: whether it is offered, the default model, whether auto mode is allowed, and how
 * often an answer may use its tools. The providers follow, each with its key and its models.
 * Nothing is kept until it is saved, and then all of it is. What keeps it from being saved is
 * said beside Save, and where it is to be put right. A model in the form can be tried before
 * that: its provider is asked once, with that model and the key the form names for the provider.
 */
function AgentForm({ kept }: { kept: Agent }) {
  const queryClient = useQueryClient()
  const allowed = useAllowed()
  const formId = useId()
  const [isEnabled, setIsEnabled] = useState(kept.isEnabled)
  const [providers, setProviders] = useState(() => draftsOf(kept))
  const [chosen, setChosen] = useState(() => defaultOf(kept))
  const [maxRounds, setMaxRounds] = useState(String(kept.maxRounds))
  const [allowsAuto, setAllowsAuto] = useState(kept.allowsAuto)
  const [saving, setSaving] = useState(false)
  const [trying, setTrying] = useState<AgentTrialRequest | null>(null)

  // The secrets there are to name. A deployment that cannot list them names none.
  const secrets = useQuery({ queryKey: administrationKeys.secrets, queryFn: getSecrets, retry: false })
  const secretNames = secrets.data?.secrets.map((each) => each.name) ?? []

  const nameOf = (kind: AgentProviderKind) => providerNames[kind] ?? kind
  const suggestedFor = (kind: AgentProviderKind) => kept.available.find((each) => each.kind === kind)?.suggestedModel ?? ''
  // A provider that is kept and that this host cannot ask is still shown as what is kept.
  const hostHas = (kind: AgentProviderKind) => kept.available.some((each) => each.kind === kind)

  // Only what is allowed is kept, and of the models only those that are named.
  const those = providers.filter((each) => each.isAllowed)
  const namesOf = (draft: ProviderDraft) => draft.models.map((each) => each.name.trim()).filter((name) => name !== '')
  const chosenName =
    chosen === null
      ? ''
      : (those.find((each) => each.kind === chosen.kind)?.models.find((each) => each.row === chosen.row)?.name.trim() ?? '')
  const rounds = /^\d{1,4}$/.test(maxRounds.trim()) ? Number(maxRounds.trim()) : 0
  const roundsAreRight = rounds >= 1 && rounds <= mostAgentRounds
  const asked: AgentSettings = {
    isEnabled,
    providers: those.map((each) => ({ kind: each.kind, secret: each.secret === '' ? null : each.secret, models: namesOf(each) })),
    default: chosen !== null && chosenName !== '' ? { provider: chosen.kind, model: chosenName } : null,
    maxRounds: roundsAreRight ? rounds : kept.maxRounds,
    allowsAuto,
  }
  const differs = !roundsAreRight || saidBy(asked) !== saidBy(kept)

  // What keeps a provider's models from being saved, as they are typed.
  const wrongWith = (draft: ProviderDraft) => {
    const names = namesOf(draft)
    const twice = names.find((name, at) => names.indexOf(name) !== at)
    return names.some((name) => /\s/.test(name))
      ? 'The name of a model has no blank in it.'
      : twice !== undefined
        ? `The model ${twice} is listed twice. A model is listed once.`
        : null
  }

  // The models that can be the default: those of the providers that are allowed, as far as they are named.
  const choices = those.flatMap((each) =>
    each.models
      .filter((model) => isAName(model.name))
      .map((model) => ({ value: `${each.kind}:${model.row}`, label: `${model.name.trim()} (${each.kind})` })),
  )
  const chosenValue = chosen !== null && asked.default !== null ? `${chosen.kind}:${chosen.row}` : ''

  // An agent that is offered can be answered: it has a default, and each provider its key and a model.
  const lacksKey = (draft: ProviderDraft) => isEnabled && draft.secret === ''
  const lacksModel = (draft: ProviderDraft) => isEnabled && namesOf(draft).length === 0
  const lacksDefault = isEnabled && asked.default === null

  // What keeps the form from being saved, each in a sentence that says what to do about it.
  const problems = [
    ...(isEnabled && those.length === 0 ? ['Allow at least one provider, with its key and a model, before the agent is offered.'] : []),
    ...those.flatMap((each) => [
      ...(hostHas(each.kind) ? [] : [`This host has no way to ask ${nameOf(each.kind)}. Do not allow it here.`]),
      ...(lacksKey(each) ? [`Choose the key of ${nameOf(each.kind)}, or do not allow it.`] : []),
      ...(lacksModel(each) ? [`Give ${nameOf(each.kind)} at least one model, or do not allow it.`] : []),
      ...(wrongWith(each) !== null ? [`${nameOf(each.kind)}: ${wrongWith(each)}`] : []),
    ]),
    ...(lacksDefault && those.length > 0 ? ['Choose the default model.'] : []),
    ...(roundsAreRight ? [] : [`Most tool rounds in one answer is a whole number from 1 to ${mostAgentRounds.toLocaleString('en')}.`]),
  ]
  const canSave = differs && problems.length === 0

  const change = (kind: AgentProviderKind, to: (draft: ProviderDraft) => ProviderDraft) =>
    setProviders((all) => all.map((each) => (each.kind === kind ? to(each) : each)))

  // A provider that is allowed for the first time begins with the model its host suggests,
  // which is the default where there is none yet.
  const allow = (draft: ProviderDraft, isAllowed: boolean) => {
    const models = isAllowed && draft.models.length === 0 ? [{ row: 1, name: suggestedFor(draft.kind) }] : draft.models
    change(draft.kind, (each) => ({ ...each, isAllowed, models }))
    const first = models.find((each) => isAName(each.name))
    if (isAllowed && asked.default === null && first !== undefined) {
      setChosen({ kind: draft.kind, row: first.row })
    }
  }

  const addModel = (draft: ProviderDraft) =>
    change(draft.kind, (each) => ({
      ...each,
      models: [...each.models, { row: Math.max(0, ...each.models.map((model) => model.row)) + 1, name: '' }],
    }))

  const removeModel = (draft: ProviderDraft, row: number) => {
    change(draft.kind, (each) => ({ ...each, models: each.models.filter((model) => model.row !== row) }))
    if (chosen !== null && chosen.kind === draft.kind && chosen.row === row) {
      setChosen(null)
    }
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canSave) {
      setSaving(true)
    }
  }

  const revert = () => {
    setIsEnabled(kept.isEnabled)
    setProviders(draftsOf(kept))
    setChosen(defaultOf(kept))
    setMaxRounds(String(kept.maxRounds))
    setAllowsAuto(kept.allowsAuto)
  }

  return (
    <>
      <form className="panel agent-card" onSubmit={submit} noValidate>
        {/* Someone who is not an administrator reads what is kept: nothing in the form can be changed. */}
        <fieldset className="bare" disabled={!allowed.administer}>
          <section className="agent-section" aria-labelledby={`${formId}-general`}>
            <h3 className="agent-section-title" id={`${formId}-general`}>
              General
            </h3>

            <label className="check-field" htmlFor={`${formId}-enabled`}>
              <input
                id={`${formId}-enabled`}
                type="checkbox"
                checked={isEnabled}
                aria-describedby={`${formId}-enabled-hint`}
                onChange={(event) => setIsEnabled(event.target.checked)}
              />
              <span>Offer the agent to the users</span>
            </label>
            <p className="field-hint agent-check-hint" id={`${formId}-enabled-hint`}>
              Unticked, nobody is offered the agent, and everything else here is kept for when it is offered again.
            </p>

            <div className="field">
              <label htmlFor={`${formId}-default`}>Default model</label>
              <select
                id={`${formId}-default`}
                className="mono"
                value={chosenValue}
                disabled={choices.length === 0}
                aria-describedby={`${formId}-default-hint`}
                onChange={(event) => {
                  const [kind, row] = event.target.value.split(':')
                  setChosen(event.target.value === '' ? null : { kind: kind as AgentProviderKind, row: Number(row) })
                }}
              >
                <option value="">{choices.length === 0 ? 'Allow a provider and a model first' : 'Choose a model'}</option>
                {choices.map((each) => (
                  <option key={each.value} value={each.value}>
                    {each.label}
                  </option>
                ))}
              </select>
              <p className="field-hint" id={`${formId}-default-hint`}>
                The model that answers a chat. It is one of the models allowed under Providers.
              </p>
              {lacksDefault && <p className="field-error">An agent that is offered has a default model.</p>}
            </div>

            <label className="check-field" htmlFor={`${formId}-auto`}>
              <input
                id={`${formId}-auto`}
                type="checkbox"
                checked={allowsAuto}
                aria-describedby={`${formId}-auto-hint`}
                onChange={(event) => setAllowsAuto(event.target.checked)}
              />
              <span>Allow auto mode</span>
            </label>
            <p className="field-hint agent-check-hint" id={`${formId}-auto-hint`}>
              Unticked, every change the agent wants to make is put to its user, who confirms it before it is made.
              Ticked, someone who may change what the warehouse holds can set a chat of theirs to auto mode, in which
              the agent makes every change at once, under their name, without asking first: also one that removes
              something or clears a table.
            </p>

            <div className="field agent-rounds">
              <label htmlFor={`${formId}-rounds`}>Most tool rounds in one answer</label>
              <input
                id={`${formId}-rounds`}
                type="text"
                inputMode="numeric"
                value={maxRounds}
                maxLength={4}
                autoComplete="off"
                aria-describedby={`${formId}-rounds-hint`}
                onChange={(event) => setMaxRounds(event.target.value)}
              />
              <p className="field-hint" id={`${formId}-rounds-hint`}>
                How often the agent may use its tools in a row for one answer, from 1 to{' '}
                {mostAgentRounds.toLocaleString('en')}. An answer that reaches it ends there, and can be asked to go on.
              </p>
              {!roundsAreRight && (
                <p className="field-error">A whole number from 1 to {mostAgentRounds.toLocaleString('en')}.</p>
              )}
            </div>
          </section>

          <section className="agent-section" aria-labelledby={`${formId}-providers`}>
            <h3 className="agent-section-title" id={`${formId}-providers`}>
              Providers
            </h3>
            <p className="field-hint agent-section-hint">
              Who may answer for the agent, and with which models. The chats, what the agent may do for whom, and what
              a person confirms are this deployment's own, whichever provider answers.
            </p>
            {providers.length === 0 && <p className="muted">This host can ask no provider.</p>}

            {providers.map((draft) => {
              const fieldId = `${formId}-${draft.kind}`
              const suggested = suggestedFor(draft.kind)
              const namesAMissingSecret = draft.secret !== '' && secrets.isSuccess && !secretNames.includes(draft.secret)
              const wrong = wrongWith(draft)
              return (
                <div className="agent-provider" role="group" aria-label={nameOf(draft.kind)} key={draft.kind}>
                  <label className="check-field" htmlFor={`${fieldId}-allowed`}>
                    <input
                      id={`${fieldId}-allowed`}
                      type="checkbox"
                      checked={draft.isAllowed}
                      onChange={(event) => allow(draft, event.target.checked)}
                    />
                    <span>
                      Allow {nameOf(draft.kind)}
                      {!hostHas(draft.kind) && ' (not on this host)'}
                    </span>
                  </label>
                  {draft.isAllowed && !hostHas(draft.kind) && (
                    <p className="field-error">
                      This host has no way to ask this provider, so the settings cannot be saved while it is allowed.
                    </p>
                  )}

                  {draft.isAllowed && (
                    <>
                      <div className="field">
                        <label htmlFor={`${fieldId}-secret`}>Key</label>
                        <select
                          id={`${fieldId}-secret`}
                          className="mono"
                          value={draft.secret}
                          aria-describedby={`${fieldId}-secret-hint`}
                          onChange={(event) => change(draft.kind, (each) => ({ ...each, secret: event.target.value }))}
                        >
                          <option value="">Choose a secret</option>
                          {namesAMissingSecret && <option value={draft.secret}>{draft.secret} (not there)</option>}
                          {secretNames.map((each) => (
                            <option key={each} value={each}>
                              {each}
                            </option>
                          ))}
                        </select>
                        <p className="field-hint" id={`${fieldId}-secret-hint`}>
                          The secret that holds the key the provider gave for its API. It is kept under{' '}
                          <Link to="/administration/secrets">Secrets</Link> and named here, so the key is never typed
                          into this form or shown.
                        </p>
                        {lacksKey(draft) && (
                          <p className="field-error">An agent that is offered has the key of each provider it allows.</p>
                        )}
                        {namesAMissingSecret && (
                          <p className="field-error">
                            This deployment has no secret named <span className="mono">{draft.secret}</span>. This
                            provider answers nobody until it has, or another is named.
                          </p>
                        )}
                      </div>

                      <div className="field">
                        <span className="field-label" id={`${fieldId}-models`}>
                          Models
                        </span>
                        <ul className="agent-models" aria-labelledby={`${fieldId}-models`}>
                          {draft.models.map((model, at) => {
                            const called = `model ${at + 1} of ${draft.kind}`
                            const isDefault =
                              asked.default !== null && chosen !== null && chosen.kind === draft.kind && chosen.row === model.row
                            return (
                              <li className="agent-model" key={model.row}>
                                <input
                                  type="text"
                                  className="mono"
                                  value={model.name}
                                  maxLength={maxAgentModelLength}
                                  placeholder={suggested}
                                  autoComplete="off"
                                  spellCheck={false}
                                  aria-label={`Model ${at + 1} of ${draft.kind}`}
                                  aria-describedby={`${fieldId}-models-hint`}
                                  onChange={(event) =>
                                    change(draft.kind, (each) => ({
                                      ...each,
                                      models: each.models.map((other) =>
                                        other.row === model.row ? { ...other, name: event.target.value } : other,
                                      ),
                                    }))
                                  }
                                />
                                {isDefault && <span className="badge">Default</span>}
                                <button
                                  type="button"
                                  className="button small for-administrator"
                                  disabled={!isAName(model.name) || draft.secret === '' || !hostHas(draft.kind)}
                                  aria-label={`Try ${called}`}
                                  aria-describedby={`${formId}-try-hint`}
                                  onClick={() =>
                                    setTrying({ provider: draft.kind, model: model.name.trim(), secret: draft.secret })
                                  }
                                >
                                  Try
                                </button>
                                <button
                                  type="button"
                                  className="button small for-administrator"
                                  aria-label={`Remove ${called}`}
                                  onClick={() => removeModel(draft, model.row)}
                                >
                                  Remove
                                </button>
                              </li>
                            )
                          })}
                        </ul>
                        {wrong !== null && <p className="field-error">{wrong}</p>}
                        {lacksModel(draft) && (
                          <p className="field-error">An agent that is offered has a model of each provider it allows.</p>
                        )}
                        <div>
                          <button
                            type="button"
                            className="button small for-administrator"
                            disabled={draft.models.length >= maxAgentModels}
                            onClick={() => addModel(draft)}
                          >
                            Add a model
                          </button>
                        </div>
                        <p className="field-hint" id={`${fieldId}-models-hint`}>
                          The models a chat can be answered by, each as its provider writes it
                          {suggested !== '' && (
                            <>
                              , such as <span className="mono">{suggested}</span>
                            </>
                          )}
                          , {maxAgentModels} at most.
                        </p>
                      </div>
                    </>
                  )}
                </div>
              )
            })}

            <p className="field-hint agent-try-hint" id={`${formId}-try-hint`}>
              Try asks the provider for one short answer from that model, with the key the form names now, saved or
              not, which tells whether the provider knows the model. The answer is a real one, which the account of
              the key is charged for as for any other.
            </p>
          </section>

          <div className="note" role="note">
            <p>
              What the agent reads for a user is sent to the provider, so that it can answer: what the user writes,
              and what the agent looks up for them with their own access, rows of data included. Whether that may
              leave this deployment is to be settled before the agent is offered.
            </p>
          </div>

          {problems.length > 0 && (
            <div className="note error agent-problems" role="alert">
              <p>The settings cannot be saved yet.</p>
              <ul>
                {problems.map((each) => (
                  <li key={each}>{each}</li>
                ))}
              </ul>
            </div>
          )}

          <footer className="agent-actions">
            <button type="submit" className="button primary for-administrator" disabled={!canSave}>
              Save
            </button>
            <button type="button" className="button for-administrator" disabled={!differs} onClick={revert}>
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

      {saving && (
        <ConfirmChangeDialog
          title="Change the agent's settings"
          confirmLabel="Save"
          whyIsKeptIn="the history of the agent's settings"
          preview={() => previewSetAgent(asked)}
          apply={(_, why) => setAgent(asked, why)}
          onClose={() => setSaving(false)}
          onDone={() => {
            setSaving(false)
            // The secrets the agent names are said under Secrets too.
            void queryClient.invalidateQueries({ queryKey: administrationKeys.agent })
            void queryClient.invalidateQueries({ queryKey: administrationKeys.secrets })
            // And whether the agent can be chatted with is asked again, so that it is offered or taken away at once.
            void queryClient.invalidateQueries({ queryKey: agentKeys.availability })
          }}
        >
          <p>{whatSavingMeans(asked, kept)}</p>
        </ConfirmChangeDialog>
      )}

      {trying !== null && <TryDialog asked={trying} onClose={() => setTrying(null)} />}
    </>
  )
}

/** What saving the settings means for the users, in a sentence. */
function whatSavingMeans(asked: AgentSettings, kept: AgentSettings) {
  if (asked.isEnabled && !kept.isEnabled) {
    return 'The agent is offered to the users from now on, answered by the model that is the default.'
  }

  if (!asked.isEnabled && kept.isEnabled) {
    return 'The agent is no longer offered to the users. What is said of its providers is kept.'
  }

  return asked.isEnabled
    ? 'The agent stays offered to the users, and is answered as the form says from the next request on.'
    : 'What is said of the providers is kept. The agent is not offered to the users.'
}

/**
 * Asks a provider once, with a model and the key the form names, and shows what it answered or
 * why it did not. It asks as it opens and not again by itself, since each time is charged for.
 */
function TryDialog({ asked, onClose }: { asked: AgentTrialRequest; onClose: () => void }) {
  const dialogId = useId()
  const company = providerCompanies[asked.provider] ?? asked.provider
  const trial = useQuery({
    queryKey: [...administrationKeys.agent, 'try', dialogId],
    queryFn: () => tryAgent(asked),
    gcTime: 0,
    staleTime: Infinity,
    retry: false,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  })

  return (
    <Dialog title="Try the agent's provider" onClose={onClose}>
      <div className="dialog-body">
        {trial.isFetching && <Loading label={`Asking ${company}…`} />}
        {!trial.isFetching && trial.isError && <ErrorNote error={trial.error} onRetry={() => trial.refetch()} />}
        {!trial.isFetching && trial.data && (
          <>
            {trial.data.end === 'Declined' ? (
              <div className="note warning" role="alert">
                <p>
                  The provider let the deployment in and declined to answer. {trial.data.explanation}
                </p>
              </div>
            ) : (
              <div className="note ok" role="status">
                <p>The provider answered.</p>
              </div>
            )}
            <dl className="values agent-trial">
              {trial.data.text !== null && (
                <div>
                  <dt>It said</dt>
                  <dd>{trial.data.text}</dd>
                </div>
              )}
              <div>
                <dt>Model that answered</dt>
                <dd className="mono">{trial.data.model}</dd>
              </div>
              {trial.data.inputTokens !== null && trial.data.outputTokens !== null && (
                <div>
                  <dt>Tokens counted</dt>
                  <dd>
                    {trial.data.inputTokens.toLocaleString()} read, {trial.data.outputTokens.toLocaleString()} written
                  </dd>
                </div>
              )}
            </dl>
            {trial.data.end === 'CutOff' && (
              <p className="muted">The answer reached the most the provider writes in one answer, and stops short.</p>
            )}
            <p className="muted">Nothing was kept of this: no chat, and no change to the settings.</p>
          </>
        )}
      </div>
      <footer className="dialog-footer">
        <button type="button" className="button" onClick={onClose}>
          Close
        </button>
      </footer>
    </Dialog>
  )
}
