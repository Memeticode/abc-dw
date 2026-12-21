import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import {
  administrationKeys,
  getAgent,
  getSecrets,
  maxAgentModelLength,
  previewSetAgent,
  setAgent,
  tryAgent,
  type Agent,
  type AgentProviderKind,
  type AgentSettings,
} from '../../api/administration'
import { agentKeys } from '../../api/agent'
import { isNotSetUp } from '../../api/client'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { useAllowed } from '../../shell/session'
import { formatMoment } from '../referenceData/values'

/** What a provider is called where it is chosen, and whose it is. */
const providerNames: Record<AgentProviderKind, string> = { Claude: 'Claude, by Anthropic' }

/** Who a provider is, in a word, for a sentence that names who is asked. */
const providerCompanies: Record<AgentProviderKind, string> = { Claude: 'Anthropic' }

/**
 * Whether this deployment offers its users an agent, and which provider answers for it: the
 * provider, the model, and the secret that holds the key. It is read here, changed here, and
 * kept in the database, so it needs the database to be set up. No key is typed here: it is
 * kept under Secrets and named.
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
 * The form for the agent's settings. Nothing is kept until it is saved, and then all of it is.
 * What is in the form can be tried before that: the provider is asked once, with the model and
 * the key the form names.
 */
function AgentForm({ kept }: { kept: Agent }) {
  const queryClient = useQueryClient()
  const allowed = useAllowed()
  const formId = useId()
  const [isEnabled, setIsEnabled] = useState(kept.isEnabled)
  const [provider, setProvider] = useState<AgentProviderKind | ''>(kept.provider ?? '')
  const [model, setModel] = useState(kept.model ?? '')
  const [secret, setSecret] = useState(kept.secret ?? '')
  const [saving, setSaving] = useState(false)
  const [trying, setTrying] = useState(false)

  // The secrets there are to name. A deployment that cannot list them names none.
  const secrets = useQuery({ queryKey: administrationKeys.secrets, queryFn: getSecrets, retry: false })
  const secretNames = secrets.data?.secrets.map((each) => each.name) ?? []
  const namesAMissingSecret = secret !== '' && secrets.isSuccess && !secretNames.includes(secret)

  // A provider that is kept and that this host cannot ask is still shown as what is kept.
  const hostHasProvider = provider === '' || kept.providers.some((each) => each.kind === provider)
  const suggestedModel = kept.providers.find((each) => each.kind === provider)?.suggestedModel ?? ''

  // A model and a key are those of a provider: without one, neither is kept.
  const asked: AgentSettings = {
    isEnabled,
    provider: provider === '' ? null : provider,
    model: provider === '' || model.trim() === '' ? null : model.trim(),
    secret: provider === '' || secret === '' ? null : secret,
  }
  const differs =
    asked.isEnabled !== kept.isEnabled ||
    asked.provider !== kept.provider ||
    asked.model !== kept.model ||
    asked.secret !== kept.secret
  const isComplete = asked.provider !== null && asked.model !== null && asked.secret !== null
  const modelHasABlank = /\s/.test(model.trim())
  const canSave = differs && !modelHasABlank && (isComplete || !isEnabled)

  const chooseProvider = (chosen: AgentProviderKind | '') => {
    setProvider(chosen)
    if (chosen === '') {
      setModel('')
      setSecret('')
    } else if (model.trim() === '') {
      setModel(kept.providers.find((each) => each.kind === chosen)?.suggestedModel ?? '')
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
    setProvider(kept.provider ?? '')
    setModel(kept.model ?? '')
    setSecret(kept.secret ?? '')
  }

  return (
    <>
      <form className="panel agent-card" onSubmit={submit} noValidate>
        {/* Someone who is not an administrator reads what is kept: nothing in the form can be changed. */}
        <fieldset className="bare" disabled={!allowed.administer}>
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
          <p className="field-hint agent-offer-hint" id={`${formId}-enabled-hint`}>
            Unticked, nobody is offered the agent, and what is said of its provider below is kept for when it is
            offered again.
          </p>
          {isEnabled && !isComplete && (
            <p className="field-error" role="alert">
              An agent that is offered names its provider, the model that answers, and the secret that holds the key.
            </p>
          )}

          <div className="field">
            <label htmlFor={`${formId}-provider`}>Provider</label>
            <select
              id={`${formId}-provider`}
              value={provider}
              aria-describedby={`${formId}-provider-hint`}
              onChange={(event) => chooseProvider(event.target.value as AgentProviderKind | '')}
            >
              <option value="">None</option>
              {!hostHasProvider && (
                <option value={provider}>{providerNames[provider] ?? provider} (not on this host)</option>
              )}
              {kept.providers.map((each) => (
                <option key={each.kind} value={each.kind}>
                  {providerNames[each.kind] ?? each.kind}
                </option>
              ))}
            </select>
            <p className="field-hint" id={`${formId}-provider-hint`}>
              Who answers for the agent. The chats, what the agent may do for whom, and what a person confirms are
              this deployment's own, whichever provider answers.
            </p>
          </div>

          <div className="field">
            <label htmlFor={`${formId}-model`}>Model</label>
            <input
              id={`${formId}-model`}
              type="text"
              className="mono"
              value={model}
              maxLength={maxAgentModelLength}
              placeholder={suggestedModel}
              disabled={provider === ''}
              autoComplete="off"
              spellCheck={false}
              aria-describedby={`${formId}-model-hint`}
              onChange={(event) => setModel(event.target.value)}
            />
            <p className="field-hint" id={`${formId}-model-hint`}>
              The model that answers, as its provider writes it
              {suggestedModel !== '' && (
                <>
                  , such as <span className="mono">{suggestedModel}</span>
                </>
              )}
              . Which models there are is the provider's to say: Try tells whether it knows this one.
            </p>
            {modelHasABlank && <p className="field-error">The name of a model has no blank in it.</p>}
          </div>

          <div className="field">
            <label htmlFor={`${formId}-secret`}>Key</label>
            <select
              id={`${formId}-secret`}
              className="mono"
              value={secret}
              disabled={provider === ''}
              aria-describedby={`${formId}-secret-hint`}
              onChange={(event) => setSecret(event.target.value)}
            >
              <option value="">Choose a secret</option>
              {namesAMissingSecret && <option value={secret}>{secret} (not there)</option>}
              {secretNames.map((each) => (
                <option key={each} value={each}>
                  {each}
                </option>
              ))}
            </select>
            <p className="field-hint" id={`${formId}-secret-hint`}>
              The key the provider gave for its API is kept under <Link to="/administration/secrets">Secrets</Link>{' '}
              and named here, so it is never typed into this form or shown. It is sent to the provider with each
              request and to nobody else.
            </p>
            {namesAMissingSecret && (
              <p className="field-error">
                This deployment has no secret named <span className="mono">{secret}</span>. Nobody can be answered
                until it has, or another is named.
              </p>
            )}
          </div>

          <div className="note" role="note">
            <p>
              What the agent reads for a user is sent to the provider, so that it can answer: what the user writes,
              and what the agent looks up for them with their own access, rows of data included. Whether that may
              leave this deployment is to be settled before the agent is offered.
            </p>
          </div>

          <footer className="agent-actions">
            <button type="submit" className="button primary for-administrator" disabled={!canSave}>
              Save
            </button>
            <button type="button" className="button for-administrator" disabled={!differs} onClick={revert}>
              Discard changes
            </button>
            <button
              type="button"
              className="button for-administrator"
              disabled={!isComplete || modelHasABlank || !hostHasProvider}
              aria-describedby={`${formId}-try-hint`}
              onClick={() => setTrying(true)}
            >
              Try
            </button>
            {kept.changedAt !== null && (
              <span className="muted">
                Last changed {formatMoment(kept.changedAt)} by {kept.changedBy ?? 'someone unknown'}
              </span>
            )}
            <p className="field-hint" id={`${formId}-try-hint`}>
              Try asks the provider for one short answer with what the form says now, saved or not. The answer is a
              real one, which the account of the key is charged for as for any other.
            </p>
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
            // The secret the agent names is said under Secrets too.
            void queryClient.invalidateQueries({ queryKey: administrationKeys.agent })
            void queryClient.invalidateQueries({ queryKey: administrationKeys.secrets })
            // And whether the agent can be chatted with is asked again, so that it is offered or taken away at once.
            void queryClient.invalidateQueries({ queryKey: agentKeys.availability })
          }}
        >
          <p>{whatSavingMeans(asked, kept)}</p>
        </ConfirmChangeDialog>
      )}

      {trying && asked.provider !== null && <TryDialog asked={asked} onClose={() => setTrying(false)} />}
    </>
  )
}

/** What saving the settings means for the users, in a sentence. */
function whatSavingMeans(asked: AgentSettings, kept: AgentSettings) {
  if (asked.isEnabled && !kept.isEnabled) {
    return 'The agent is offered to the users from now on, answered by the provider and the model the form names.'
  }

  if (!asked.isEnabled && kept.isEnabled) {
    return 'The agent is no longer offered to the users. What is said of its provider is kept.'
  }

  return asked.isEnabled
    ? 'The agent stays offered to the users, and is answered as the form says from the next request on.'
    : 'What is said of the provider is kept. The agent is not offered to the users.'
}

/**
 * Asks the provider once, with what the form says, and shows what it answered or why it did
 * not. It asks as it opens and not again by itself, since each time is charged for.
 */
function TryDialog({ asked, onClose }: { asked: AgentSettings; onClose: () => void }) {
  const dialogId = useId()
  const company = asked.provider === null ? 'the provider' : (providerCompanies[asked.provider] ?? asked.provider)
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
