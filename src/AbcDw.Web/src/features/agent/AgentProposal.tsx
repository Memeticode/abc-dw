import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import {
  agentKeys,
  confirmAgentProposal,
  dismissAgentProposal,
  previewAgentImport,
  previewAgentProposal,
  type AgentChatDetail,
  type AgentChatMessage,
  type AgentToolCall,
} from '../../api/agent'
import { ConfirmChangeDialog } from '../../components/ConfirmChangeDialog'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import type { AgentProposalShown } from './proposals'

/** What a tool was given, laid out to be read. */
function laidOut(input: string) {
  try {
    return JSON.stringify(JSON.parse(input), null, 2)
  } catch {
    return input
  }
}

/** The tools whose change takes a table with its rows away for good, which is confirmed by typing the ID of what goes. */
const typedToConfirm = ['reference_drop', 'transformation_remove']

/** The ID a tool was given of what it is about, when it was given one. */
function idOf(input: string): string | undefined {
  try {
    const id = (JSON.parse(input) as { id?: unknown }).id
    return typeof id === 'string' ? id : undefined
  } catch {
    return undefined
  }
}

/** Whether an answer that is kept is one of the pages', which a change can have made stale: not the agent's own, and not a preview. */
const isOfThePages = (query: { queryKey: readonly unknown[] }) =>
  query.queryKey[0] !== agentKeys.chats[0] && query.queryKey[0] !== 'preview' && query.queryKey[0] !== 'agent-proposal-preview'

interface AgentProposalCardProps {
  chatId: string
  call: AgentToolCall
  proposal: AgentProposalShown
  /** Whether an answer is being written in the chat, during which nothing is decided. */
  isAnswering: boolean
}

/**
 * A change the agent proposed. Nothing is changed by its being proposed: the card says what
 * the change is, and its user confirms it, after looking at what it would do, or dismisses it.
 * Confirmed, the change is made as the user's own, and the agent goes on with what came of it.
 */
export function AgentProposalCard({ chatId, call, proposal, isAnswering }: AgentProposalCardProps) {
  const queryClient = useQueryClient()
  const [reviewing, setReviewing] = useState(false)

  /** The chat has what was decided, and the agent is asked to go on: the panel follows from there. */
  const decided = (message: AgentChatMessage) => {
    queryClient.setQueryData<AgentChatDetail>(agentKeys.chat(chatId), (held) =>
      held === undefined
        ? held
        : {
            ...held,
            isAnswering: true,
            awaitsAnswer: false,
            messages: [...held.messages.filter((each) => each.number !== message.number), message],
          },
    )
  }

  /** What the pages show may have changed with what was made, so they read it again. The chats are the panel's own. */
  const confirmed = (message: AgentChatMessage) => {
    setReviewing(false)
    decided(message)
    void queryClient.invalidateQueries({ predicate: isOfThePages })
  }

  const dismiss = useMutation({ mutationFn: () => dismissAgentProposal(chatId, call.id), onSuccess: decided })
  const isDangerous = ['drop', 'delete', 'remove'].some((word) => call.tool.includes(word))

  return (
    <div className={`agent-proposal ${proposal.state.toLowerCase()}`} role="group" aria-label={`Proposed change: ${call.tool}`}>
      <p className="agent-proposal-what">
        <strong>Proposed change</strong>
        <span className="mono">{call.tool}</span>
      </p>
      {call.does !== null && <p>{call.does}</p>}
      <pre>{laidOut(call.input)}</pre>

      {proposal.state === 'Open' && (
        <div className="agent-proposal-decide">
          <button
            type="button"
            className={`button small ${isDangerous ? 'danger solid' : 'primary'}`}
            disabled={isAnswering || dismiss.isPending}
            onClick={() => setReviewing(true)}
          >
            Review and confirm
          </button>
          <button type="button" className="button small" disabled={isAnswering || dismiss.isPending} onClick={() => dismiss.mutate()}>
            Dismiss
          </button>
          <span className="muted">Nothing is changed until you confirm.</span>
        </div>
      )}
      {proposal.state === 'Made' && (
        <p className="agent-proposal-state made" role="status">
          You confirmed this, and it was made.
        </p>
      )}
      {proposal.state === 'Refused' && (
        <div className="note error" role="note">
          <p>You confirmed this, and it could not be made. {proposal.decision?.content}</p>
        </div>
      )}
      {proposal.state === 'Dismissed' && <p className="agent-proposal-state">You dismissed this. Nothing was changed.</p>}
      {proposal.state === 'Lapsed' && (
        <p className="agent-proposal-state">This lapsed when you wrote something else. Nothing was changed.</p>
      )}
      {dismiss.isError && <ErrorNote error={dismiss.error} />}

      {reviewing && call.preview === 'Plan' && (
        <ConfirmChangeDialog
          title={`Confirm: ${call.tool}`}
          confirmLabel="Confirm and make the change"
          confirmWithWarningsLabel="Confirm, accept what it costs, and make the change"
          danger={isDangerous}
          typeToConfirm={typedToConfirm.includes(call.tool) ? idOf(call.input) : undefined}
          whyIsKeptIn={call.keepsWhy ? 'the history of what is changed' : undefined}
          preview={() => previewAgentProposal(chatId, call.id)}
          apply={(plan, why) => confirmAgentProposal(chatId, call.id, why, plan.warnings.length > 0)}
          onClose={() => setReviewing(false)}
          onDone={() => {
            setReviewing(false)
            void queryClient.invalidateQueries({ queryKey: agentKeys.chat(chatId) })
            void queryClient.invalidateQueries({ predicate: isOfThePages })
          }}
        >
          <p>
            The agent proposed this change. Confirmed, it is made as your own, under your name.{' '}
            {call.does}
          </p>
          <pre className="agent-proposal-input">{laidOut(call.input)}</pre>
        </ConfirmChangeDialog>
      )}
      {reviewing && call.preview !== 'Plan' && (
        <ConfirmWithoutPlanDialog chatId={chatId} call={call} isDangerous={isDangerous} onClose={() => setReviewing(false)} onDone={confirmed} />
      )}
    </div>
  )
}

interface ConfirmWithoutPlanDialogProps {
  chatId: string
  call: AgentToolCall
  isDangerous: boolean
  onClose: () => void
  onDone: (decided: AgentChatMessage) => void
}

/**
 * Confirms a change whose steps the deployment does not lay out beforehand, such as a change
 * of rows: the change is shown as what it was proposed as, an import with how many rows it
 * would add, change, and remove, and its user says why it is made, or leaves that, where
 * the deployment keeps why.
 */
function ConfirmWithoutPlanDialog({ chatId, call, isDangerous, onClose, onDone }: ConfirmWithoutPlanDialogProps) {
  const dialogId = useId()
  const [why, setWhy] = useState('')
  const would = useQuery({
    queryKey: ['agent-proposal-preview', dialogId],
    queryFn: () => previewAgentImport(chatId, call.id),
    enabled: call.preview === 'Import',
    gcTime: 0,
    staleTime: Infinity,
    retry: false,
    refetchOnWindowFocus: false,
  })
  const confirm = useMutation({ mutationFn: () => confirmAgentProposal(chatId, call.id, why), onSuccess: onDone })
  const cannot = call.preview === 'Import' && (would.isPending || would.isError || (would.data?.problems.length ?? 0) > 0)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!cannot && !confirm.isPending) confirm.mutate()
  }

  return (
    <Dialog title={`Confirm: ${call.tool}`} onClose={onClose} wide>
      <form className="dialog-form" onSubmit={submit}>
        <div className="dialog-body">
          <p>
            The agent proposed this change. Confirmed, it is made as your own, under your name. {call.does}
          </p>
          <pre className="agent-proposal-input">{laidOut(call.input)}</pre>

          {call.preview === 'Import' && would.isPending && <Loading label="Working out what this will do…" />}
          {would.isError && <ErrorNote error={would.error} onRetry={() => void would.refetch()} />}
          {would.data && would.data.problems.length > 0 && (
            <div className="note error" role="alert">
              <p>This import cannot be made.</p>
              <ul>
                {would.data.problems.map((problem, at) => (
                  <li key={at}>{problem.message}</li>
                ))}
              </ul>
            </div>
          )}
          {would.data && would.data.problems.length === 0 && (
            <p role="status">
              Of {would.data.rows} rows given, this will add {would.data.added}, change {would.data.changed}, leave{' '}
              {would.data.unchanged} as they are, and remove {would.data.removed}.
            </p>
          )}

          {call.keepsWhy && (
            <div className="field comment-field">
              <label htmlFor={`${dialogId}-why`}>
                <span>Why</span>
                <span className="field-kind">Optional</span>
              </label>
              <textarea
                id={`${dialogId}-why`}
                rows={2}
                maxLength={2000}
                placeholder="Why this change is made. It is kept in the history of what is changed."
                value={why}
                onChange={(event) => setWhy(event.target.value)}
              />
            </div>
          )}
          {confirm.isError && <ErrorNote error={confirm.error} />}
        </div>

        <footer className="dialog-footer">
          <button type="button" className="button" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className={`button ${isDangerous ? 'danger solid' : 'primary'}`} disabled={cannot || confirm.isPending}>
            {confirm.isPending ? 'Working…' : 'Confirm and make the change'}
          </button>
        </footer>
      </form>
    </Dialog>
  )
}
