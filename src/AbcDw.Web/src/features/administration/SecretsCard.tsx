import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import {
  administrationKeys,
  forgetSecret,
  getSecrets,
  keepSecret,
  maxSecretLength,
  maxSecretNameLength,
  previewForgetSecret,
  previewKeepSecret,
  sealSecretsAgain,
  type Secret,
} from '../../api/administration'
import { isNotSetUp } from '../../api/client'
import { connectionKeys } from '../../api/connections'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import { PencilIcon, PlusIcon, TrashIcon } from '../../components/icons'
import { formatMoment } from '../referenceData/values'

/** A secret that is about to be kept, as it was typed: its name, its value, and what it is for. */
interface Asked {
  name: string
  value: string
  description: string | null
  /** The connections that sign in with it now, which take its new value with it. */
  usedBy: string[]
}

/**
 * The deployment's secrets: the passwords, keys, and whatever else lets AbcDw into another
 * system. They are listed by name, with where each comes from and what uses it (connections,
 * sign-in methods, the agent), and kept, given another value, and taken away here. A value is typed here and is
 * never shown again, here or anywhere: it is encrypted before it is written.
 */
export function SecretsCard() {
  const queryClient = useQueryClient()
  const [creating, setCreating] = useState(false)
  const [changing, setChanging] = useState<Secret | null>(null)
  const [dropping, setDropping] = useState<Secret | null>(null)
  const secrets = useQuery({ queryKey: administrationKeys.secrets, queryFn: getSecrets })

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: administrationKeys.secrets })
    // A secret that was given another value was handed to the connections that sign in with it.
    void queryClient.invalidateQueries({ queryKey: connectionKeys.all })
  }

  const sealAgain = useMutation({ mutationFn: sealSecretsAgain, onSuccess: refresh })

  if (secrets.isPending) {
    return <Loading label="Loading the secrets…" />
  }

  if (secrets.isError) {
    return isNotSetUp(secrets.error) ? (
      <div className="note" role="status">
        <p>
          Secrets are kept in the database, which is not set up yet. Set it up under{' '}
          <Link to="/administration/engine">Engine</Link>, and secrets can be kept here.
        </p>
      </div>
    ) : (
      <ErrorNote error={secrets.error} onRetry={() => secrets.refetch()} />
    )
  }

  const { canKeep, keyId, providedDirectory, secrets: all } = secrets.data
  const underAnEarlierKey = all.filter((secret) => secret.isUnderCurrentKey === false)

  return (
    <div className="connections-part">
      {canKeep ? (
        <p className="muted">
          Kept secrets are encrypted with the key the host was given, <span className="mono">{keyId}</span> by the
          name it goes by here. The key is not in the database, so a backup of the database, or a copy of it in
          another deployment, gives no secret away without it. Keep a copy of the key somewhere safe: a secret that
          was encrypted with it cannot be read without it.
        </p>
      ) : (
        <div className="note warning" role="alert">
          <p>
            <strong>This deployment has no key to encrypt secrets with, so it keeps none.</strong>
          </p>
          <p>
            A key is 32 random bytes written as base64. It is given to the host, apart from the database, in the
            setting <span className="mono">AbcDw:Secrets:Key</span>, which is the variable{' '}
            <span className="mono">AbcDw__Secrets__Key</span>, or in a file named by{' '}
            <span className="mono">AbcDw:Secrets:KeyFile</span>. Secrets that the deployment is given from outside are
            had without one.
          </p>
        </div>
      )}
      <p className="muted">
        {providedDirectory === null ? (
          <>
            A secret can also be given to the deployment from outside, as a variable named{' '}
            <span className="mono">ABCDW_SECRET_</span> and then its name in capitals, or as a file in the folder that{' '}
            <span className="mono">AbcDw:Secrets:Directory</span> names.
          </>
        ) : (
          <>
            The deployment is also given secrets from outside: each file in{' '}
            <span className="mono">{providedDirectory}</span>, and each variable named{' '}
            <span className="mono">ABCDW_SECRET_</span> and then a name in capitals. They are changed where they are
            given.
          </>
        )}
      </p>

      <header className="connections-head">
        <h3>Secrets</h3>
        <button
          type="button"
          className="button primary small for-administrator"
          disabled={!canKeep}
          title={canKeep ? undefined : 'The deployment has no key to encrypt a secret with'}
          onClick={() => setCreating(true)}
        >
          <PlusIcon />
          New secret
        </button>
      </header>

      {underAnEarlierKey.length > 0 && (
        <div className="note warning" role="alert">
          <p>
            {underAnEarlierKey.length === 1 ? '1 secret is' : `${underAnEarlierKey.length} secrets are`} still
            encrypted with a key the deployment had before. Encrypted again with the key it has now, the earlier key
            is no longer needed.
          </p>
          <button type="button" className="button small for-administrator" disabled={sealAgain.isPending} onClick={() => sealAgain.mutate()}>
            Encrypt again with the current key
          </button>
          {sealAgain.isError && <ErrorNote error={sealAgain.error} />}
        </div>
      )}

      {all.length === 0 ? (
        <p className="muted">There is no secret yet.</p>
      ) : (
        <div className="panel">
          <table className="grid plain definition connections">
            <thead>
              <tr>
                <th scope="col">
                  <span className="th-label">Secret</span>
                </th>
                <th scope="col">
                  <span className="th-label">Comes from</span>
                </th>
                <th scope="col">
                  <span className="th-label">Used by</span>
                </th>
                <th scope="col">
                  <span className="th-label">Value given</span>
                </th>
                <th scope="col" className="actions">
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {all.map((secret) => (
                <tr key={secret.name}>
                  <td className="wrap">
                    <span className="mono">{secret.name}</span>
                    {secret.description && <div className="muted">{secret.description}</div>}
                  </td>
                  <td>{secret.origin === 'Kept' ? 'Kept here, encrypted' : 'Given to the deployment'}</td>
                  <td className="wrap">
                    {secret.usedBy.length + secret.usedBySignInMethods.length === 0 && !secret.usedByAgent && (
                      <span className="muted">Nothing</span>
                    )}
                    {secret.usedBy.length > 0 && <span className="mono">{secret.usedBy.join(', ')}</span>}
                    {secret.usedBySignInMethods.length > 0 && (
                      <div>
                        Sign-in {secret.usedBySignInMethods.length === 1 ? 'method' : 'methods'}{' '}
                        <span className="mono">{secret.usedBySignInMethods.join(', ')}</span>
                      </div>
                    )}
                    {secret.usedByAgent && (
                      <div>
                        The <Link to="/administration/agents">agent</Link>, as its provider's key
                      </div>
                    )}
                  </td>
                  <td className="wrap">
                    {secret.changedAt === null ? (
                      <span className="muted">Outside AbcDw</span>
                    ) : (
                      <>
                        {formatMoment(secret.changedAt)}
                        <div className="muted">by {secret.changedBy ?? 'someone unknown'}</div>
                      </>
                    )}
                  </td>
                  <td className="actions">
                    {secret.origin === 'Kept' && (
                      <>
                        <button
                          type="button"
                          className="icon-button for-administrator"
                          aria-label={`Give secret ${secret.name} another value`}
                          title="Give it another value"
                          disabled={!canKeep}
                          onClick={() => setChanging(secret)}
                        >
                          <PencilIcon />
                        </button>
                        <button
                          type="button"
                          className="icon-button danger for-administrator"
                          aria-label={`Delete secret ${secret.name}`}
                          title={
                            secret.usedBy.length > 0
                              ? 'A connection still signs in with it'
                              : secret.usedBySignInMethods.length > 0
                                ? 'A sign-in method is still let into its provider with it'
                                : secret.usedByAgent
                                  ? "The agent's settings still name it as its provider's key"
                                  : 'Delete'
                          }
                          disabled={secret.usedBy.length + secret.usedBySignInMethods.length > 0 || secret.usedByAgent}
                          onClick={() => setDropping(secret)}
                        >
                          <TrashIcon />
                        </button>
                      </>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {creating && (
        <SecretDialog
          taken={all.map((secret) => secret.name)}
          onClose={() => setCreating(false)}
          onDone={() => {
            setCreating(false)
            refresh()
          }}
        />
      )}

      {changing && (
        <SecretDialog
          secret={changing}
          taken={[]}
          onClose={() => setChanging(null)}
          onDone={() => {
            setChanging(null)
            refresh()
          }}
        />
      )}

      {dropping && (
        <ConfirmChangeDialog
          title={`Delete secret ${dropping.name}`}
          confirmLabel="Delete secret"
          danger
          preview={() => previewForgetSecret(dropping.name)}
          apply={() => forgetSecret(dropping.name)}
          onClose={() => setDropping(null)}
          onDone={() => {
            setDropping(null)
            refresh()
          }}
        >
          <p>What is kept of the secret is deleted. Nothing signs in with it, and its value cannot be had back.</p>
        </ConfirmChangeDialog>
      )}
    </div>
  )
}

interface SecretDialogProps {
  /** The secret that is given another value, or nothing for one that is new. */
  secret?: Secret
  /** The names that are taken, which a new secret cannot have. */
  taken: string[]
  onClose: () => void
  onDone: () => void
}

/**
 * The form for a secret: its name, when it is new, its value, and what it is for. The value
 * is typed blind, is sent once, and is then shown as the change it makes before it is kept.
 * The value a secret has is never shown: giving it another means typing it again.
 */
function SecretDialog({ secret, taken, onClose, onDone }: SecretDialogProps) {
  const formId = useId()
  const [name, setName] = useState(secret?.name ?? '')
  const [value, setValue] = useState('')
  const [description, setDescription] = useState(secret?.description ?? '')
  const [asked, setAsked] = useState<Asked | null>(null)

  const isTaken = secret === undefined && taken.includes(name.trim())
  const canReview = name.trim() !== '' && value !== '' && !isTaken

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canReview) {
      setAsked({
        name: name.trim(),
        value,
        description: description.trim() === '' ? null : description.trim(),
        usedBy: secret?.usedBy ?? [],
      })
    }
  }

  return (
    <>
      <Dialog title={secret ? `Give secret ${secret.name} another value` : 'New secret'} onClose={onClose}>
        <form className="dialog-form" onSubmit={submit} noValidate>
          <div className="dialog-body">
            {secret === undefined && (
              <div className="field">
                <label htmlFor={`${formId}-name`}>Name</label>
                <input
                  id={`${formId}-name`}
                  type="text"
                  className="mono"
                  value={name}
                  maxLength={maxSecretNameLength}
                  autoFocus
                  autoComplete="off"
                  spellCheck={false}
                  aria-describedby={`${formId}-name-hint`}
                  onChange={(event) => setName(event.target.value)}
                />
                <p className="field-hint" id={`${formId}-name-hint`}>
                  Lower-case letters, digits, and underscores, up to {maxSecretNameLength} characters. It is what a
                  connection names the secret by, and is no secret itself.
                </p>
                {isTaken && <p className="field-error">There is a secret of that name already.</p>}
              </div>
            )}

            <div className="field">
              <label htmlFor={`${formId}-value`}>{secret ? 'New value' : 'Value'}</label>
              <input
                id={`${formId}-value`}
                type="password"
                value={value}
                maxLength={maxSecretLength}
                autoFocus={secret !== undefined}
                autoComplete="new-password"
                aria-describedby={`${formId}-value-hint`}
                onChange={(event) => setValue(event.target.value)}
              />
              <p className="field-hint" id={`${formId}-value-hint`}>
                It is encrypted before it is written, with a key that is not in the database, and is never shown
                again. {secret && 'The value it has now is not kept beside the new one.'}
              </p>
            </div>

            <div className="field">
              <label htmlFor={`${formId}-description`}>
                <span>Description</span>
                <span className="field-kind">Optional</span>
              </label>
              <input
                id={`${formId}-description`}
                type="text"
                value={description}
                placeholder="What it is for"
                autoComplete="off"
                onChange={(event) => setDescription(event.target.value)}
              />
            </div>
          </div>

          <footer className="dialog-footer">
            <button type="button" className="button" onClick={onClose}>
              Cancel
            </button>
            <button type="submit" className="button primary" disabled={!canReview}>
              Review
            </button>
          </footer>
        </form>
      </Dialog>

      {asked && (
        <ConfirmChangeDialog
          title={secret ? `Give secret ${asked.name} another value` : `Keep secret ${asked.name}`}
          confirmLabel={secret ? 'Change secret' : 'Keep secret'}
          preview={() => previewKeepSecret(asked.name, asked.value, asked.description)}
          apply={(_, why) => keepSecret(asked.name, asked.value, asked.description, why)}
          onClose={() => setAsked(null)}
          onDone={onDone}
        >
          <p>
            The secret is encrypted and kept under the name <span className="mono">{asked.name}</span>.{' '}
            {asked.usedBy.length > 0 && (
              <>
                Its new value is passed to the database as the password of{' '}
                {asked.usedBy.length === 1 ? 'connection' : 'connections'}{' '}
                <span className="mono">{asked.usedBy.join(', ')}</span> in the same step, so{' '}
                {asked.usedBy.length === 1 ? 'it signs' : 'they sign'} in with it from then on.
              </>
            )}
          </p>
        </ConfirmChangeDialog>
      )}
    </>
  )
}
