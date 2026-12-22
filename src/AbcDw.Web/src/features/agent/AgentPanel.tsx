import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useId, useRef, useState, type FormEvent, type KeyboardEvent } from 'react'
import type { AgentProviderKind } from '../../api/administration'
import {
  agentKeys,
  askAgentAgain,
  deleteAgentChat,
  followAgentAnswer,
  getAgentChat,
  getAgentChats,
  isAgentNotAvailable,
  maxAgentChatTitleLength,
  maxAgentMessageLength,
  renameAgentChat,
  sendAgentMessage,
  startAgentChat,
  stopAgentAnswer,
  type AgentChat,
  type AgentChatDetail,
  type AgentChatMessage,
  type AgentToolResult,
} from '../../api/agent'
import { ApiError } from '../../api/client'
import { ErrorNote, Loading } from '../../components/Feedback'
import {
  CloseIcon,
  DockBottomIcon,
  DockRightIcon,
  HistoryIcon,
  MagicIcon,
  PencilIcon,
  PlusIcon,
  TrashIcon,
} from '../../components/icons'
import { Markdown } from '../../components/Markdown'
import { formatMoment } from '../referenceData/values'
import { AgentProposalCard } from './AgentProposal'
import { setAgentPanel, useAgentPanel, type AgentDockSide } from './panelState'
import { proposalsOf, type AgentProposalShown } from './proposals'
import { sqlOf } from './toolInput'

/** Whose a provider is, for the sentence that says where what is written goes. */
const providerCompanies: Record<AgentProviderKind, string> = { Claude: 'Anthropic' }

/** What a chat is called where it has no title yet. */
const untitled = 'Untitled chat'

interface AgentPanelProps {
  /** Which provider answers, or null when that is not known. */
  provider: AgentProviderKind | null
  /** The edge the panel is docked to. */
  side: AgentDockSide
  /** Whether there is room to dock it to either edge, so that the choice is offered. */
  canChooseSide: boolean
}

/**
 * The panel of the agent: one of the user's chats, with a box to write in under it, and
 * behind a button the list of their chats. Its head says which chat is open, starts a new
 * one, moves the panel to the other edge of the page, and closes it.
 */
export function AgentPanel({ provider, side, canChooseSide }: AgentPanelProps) {
  const { chatId } = useAgentPanel()
  const [listing, setListing] = useState(false)
  const headingId = useId()

  // The head says which chat is open, by the title the list has for it.
  const chats = useQuery({ queryKey: agentKeys.chats, queryFn: getAgentChats })
  const title = chatId === null ? 'New chat' : (chats.data?.find((chat) => chat.id === chatId)?.title ?? untitled)

  const startNew = () => {
    setAgentPanel({ chatId: null })
    setListing(false)
  }

  return (
    <aside className="agent-panel" aria-labelledby={headingId}>
      <header className="agent-head">
        <MagicIcon />
        <div className="agent-title">
          <h2 id={headingId}>Agent</h2>
          <span className="muted" title={title}>
            {listing ? 'Your chats' : title}
          </span>
        </div>
        <button
          type="button"
          className="icon-button"
          aria-label="Your chats"
          aria-pressed={listing}
          title="Your chats"
          onClick={() => setListing(!listing)}
        >
          <HistoryIcon />
        </button>
        <button type="button" className="icon-button" aria-label="New chat" title="New chat" onClick={startNew}>
          <PlusIcon />
        </button>
        {canChooseSide && (
          <button
            type="button"
            className="icon-button"
            aria-label={side === 'right' ? 'Dock at the bottom' : 'Dock to the right'}
            title={side === 'right' ? 'Dock at the bottom' : 'Dock to the right'}
            onClick={() => setAgentPanel({ side: side === 'right' ? 'bottom' : 'right' })}
          >
            {side === 'right' ? <DockBottomIcon /> : <DockRightIcon />}
          </button>
        )}
        <button
          type="button"
          className="icon-button"
          aria-label="Close the agent"
          title="Close"
          onClick={() => setAgentPanel({ isOpen: false })}
        >
          <CloseIcon />
        </button>
      </header>

      {listing ? (
        <ChatList
          chats={chats.data}
          error={chats.error}
          openId={chatId}
          onOpen={(id) => {
            setAgentPanel({ chatId: id })
            setListing(false)
          }}
          onRetry={() => void chats.refetch()}
        />
      ) : (
        // A chat is read and followed from the start whenever another is opened.
        <Conversation key={chatId ?? 'new'} chatId={chatId} provider={provider} />
      )}
    </aside>
  )
}

/** What to do about an error that says the agent is no longer available: ask again whether it is, which takes the panel away. */
function useNoticeOfUnavailability() {
  const queryClient = useQueryClient()
  return (error: unknown) => {
    if (isAgentNotAvailable(error)) {
      void queryClient.invalidateQueries({ queryKey: agentKeys.availability })
    }
  }
}

interface ChatListProps {
  /** The chats, or nothing while they are being read. */
  chats: AgentChat[] | undefined
  error: unknown
  /** The chat that is open in the panel. */
  openId: string | null
  onOpen: (id: string) => void
  onRetry: () => void
}

/** The user's chats, the one that was last added to first: each opens, takes another title, and is deleted here. */
function ChatList({ chats, error, openId, onOpen, onRetry }: ChatListProps) {
  const queryClient = useQueryClient()
  const notice = useNoticeOfUnavailability()
  const [renaming, setRenaming] = useState<{ id: string; title: string } | null>(null)
  const [deleting, setDeleting] = useState<string | null>(null)

  const changed = () => queryClient.invalidateQueries({ queryKey: agentKeys.chats })
  const rename = useMutation({
    mutationFn: ({ id, title }: { id: string; title: string }) => renameAgentChat(id, title),
    onSuccess: () => {
      setRenaming(null)
      return changed()
    },
    onError: notice,
  })
  const remove = useMutation({
    mutationFn: deleteAgentChat,
    onSuccess: (_, id) => {
      setDeleting(null)
      queryClient.removeQueries({ queryKey: agentKeys.chat(id) })
      if (id === openId) setAgentPanel({ chatId: null })
      return changed()
    },
    onError: notice,
  })

  if (chats === undefined) {
    return (
      <div className="agent-body">
        {error ? <ErrorNote error={error} onRetry={onRetry} /> : <Loading label="Loading your chats…" />}
      </div>
    )
  }

  const submitTitle = (event: FormEvent) => {
    event.preventDefault()
    if (renaming !== null) rename.mutate(renaming)
  }

  return (
    <div className="agent-body">
      {chats.length === 0 && <p className="muted">You have no chat yet. Write something to start one.</p>}
      {rename.isError && <ErrorNote error={rename.error} />}
      {remove.isError && <ErrorNote error={remove.error} />}
      <ul className="agent-chats" aria-label="Your chats">
        {chats.map((chat) => (
          <li key={chat.id} className={chat.id === openId ? 'open' : undefined}>
            {renaming?.id === chat.id ? (
              <form className="agent-chat-rename" onSubmit={submitTitle}>
                <input
                  type="text"
                  value={renaming.title}
                  maxLength={maxAgentChatTitleLength}
                  aria-label={`Title of the chat ${chat.title ?? untitled}`}
                  autoFocus
                  autoComplete="off"
                  onChange={(event) => setRenaming({ id: chat.id, title: event.target.value })}
                  onKeyDown={(event) => {
                    if (event.key === 'Escape') setRenaming(null)
                  }}
                />
                <button type="submit" className="button small primary" disabled={rename.isPending}>
                  Save
                </button>
                <button type="button" className="button small" onClick={() => setRenaming(null)}>
                  Cancel
                </button>
              </form>
            ) : deleting === chat.id ? (
              <div className="agent-chat-delete" role="alertdialog" aria-label={`Delete the chat ${chat.title ?? untitled}`}>
                <span>Delete this chat? What was said in it is gone.</span>
                <button
                  type="button"
                  className="button small danger solid"
                  disabled={remove.isPending}
                  onClick={() => remove.mutate(chat.id)}
                >
                  Delete
                </button>
                <button type="button" className="button small" onClick={() => setDeleting(null)}>
                  Cancel
                </button>
              </div>
            ) : (
              <>
                <button type="button" className="agent-chat-open" onClick={() => onOpen(chat.id)}>
                  <span className="agent-chat-title">{chat.title ?? untitled}</span>
                  <span className="muted">
                    {chat.isAnswering ? 'The agent is writing…' : formatMoment(chat.changedAt)}
                  </span>
                </button>
                <button
                  type="button"
                  className="icon-button"
                  aria-label={`Rename the chat ${chat.title ?? untitled}`}
                  title="Rename"
                  onClick={() => setRenaming({ id: chat.id, title: chat.title ?? '' })}
                >
                  <PencilIcon />
                </button>
                <button
                  type="button"
                  className="icon-button danger"
                  aria-label={`Delete the chat ${chat.title ?? untitled}`}
                  title={chat.isAnswering ? 'The agent is writing an answer in it' : 'Delete'}
                  disabled={chat.isAnswering}
                  onClick={() => setDeleting(chat.id)}
                >
                  <TrashIcon />
                </button>
              </>
            )}
          </li>
        ))}
      </ul>
    </div>
  )
}

/** What is told of an answer that is being written: which following of it tells, and the text so far. */
interface Written {
  /** Which time the answer is followed, so that what one told is not added to by the next. */
  following: number
  text: string
}

/**
 * One chat: what was said in it, the answer that is being written as it comes, and the box to
 * write in. A chat that is not started yet is started by what is first written in it.
 *
 * The answer is written by the host whether or not this is shown. So what is shown of it is
 * what the host tells from where the answer is now: a page that is loaded again in the middle
 * of an answer has what there is so far at once, and then the rest.
 */
function Conversation({ chatId, provider }: { chatId: string | null; provider: AgentProviderKind | null }) {
  const queryClient = useQueryClient()
  const notice = useNoticeOfUnavailability()
  const formId = useId()
  const [draft, setDraft] = useState('')
  const [written, setWritten] = useState<Written>({ following: 0, text: '' })
  const [lost, setLost] = useState<string | null>(null)
  const followings = useRef(0)
  /** A chat that was started for a message that was then not taken, which the next try writes to. */
  const started = useRef<string | null>(null)
  const scroller = useRef<HTMLDivElement>(null)
  const atEnd = useRef(true)

  const chat = useQuery({
    queryKey: agentKeys.chat(chatId ?? ''),
    queryFn: () => getAgentChat(chatId ?? ''),
    enabled: chatId !== null,
    retry: false,
    // While an answer is being written the chat is read again now and then, in case its events were not had.
    refetchInterval: (query) => (query.state.data?.isAnswering ? 4000 : false),
  })
  const isAnswering = chat.data?.isAnswering === true
  const messages = chat.data?.messages ?? []

  // A chat that is no longer there, such as one that was deleted elsewhere, gives way to a new one.
  const isGone = chat.error instanceof ApiError && chat.error.status === 404
  const isUnavailable = isAgentNotAvailable(chat.error)
  useEffect(() => {
    if (isGone) setAgentPanel({ chatId: null })
    if (isUnavailable) void queryClient.invalidateQueries({ queryKey: agentKeys.availability })
  }, [isGone, isUnavailable, queryClient])

  // The answer that is being written is followed for as long as the chat says one is.
  useEffect(() => {
    if (chatId === null || !isAnswering) return
    const stopped = new AbortController()
    const following = ++followings.current
    followAgentAnswer(
      chatId,
      (piece) => setWritten((so) => ({ following, text: so.following === following ? so.text + piece : piece })),
      (kept) => {
        // A message of the answer is in the chat: it is shown from there, and what is told next begins anew.
        queryClient.setQueryData<AgentChatDetail>(agentKeys.chat(chatId), (held) =>
          held === undefined
            ? held
            : { ...held, messages: [...held.messages.filter((message) => message.number !== kept.number), kept] },
        )
        setWritten({ following, text: '' })
      },
      stopped.signal,
    )
      .then((ended) => {
        // The answer is in the chat now: it is shown from there at once, and the chat is read again for the rest.
        const kept = ended.message
        if (kept !== null) {
          queryClient.setQueryData<AgentChatDetail>(agentKeys.chat(chatId), (held) =>
            held === undefined
              ? held
              : {
                  ...held,
                  isAnswering: false,
                  messages: [...held.messages.filter((message) => message.number !== kept.number), kept],
                },
          )
        }

        setLost(ended.failure)
        return queryClient.invalidateQueries({ queryKey: agentKeys.chats })
      })
      .catch((error: unknown) => {
        // Not told to the end: the chat is read again, which says whether the answer is still being written.
        if (!stopped.signal.aborted) {
          if (isAgentNotAvailable(error)) void queryClient.invalidateQueries({ queryKey: agentKeys.availability })
          else void queryClient.invalidateQueries({ queryKey: agentKeys.chat(chatId) })
        }
      })
      .finally(() => setWritten((so) => (so.following === following ? { following, text: '' } : so)))
    return () => stopped.abort()
  }, [chatId, isAnswering, queryClient])

  const send = useMutation({
    mutationFn: async (text: string) => {
      const id = chatId ?? started.current ?? (started.current = (await startAgentChat()).id)
      const message = await sendAgentMessage(id, text)
      queryClient.setQueryData<AgentChatDetail>(agentKeys.chat(id), (held) =>
        held === undefined
          ? held
          : { ...held, isAnswering: true, awaitsAnswer: false, messages: [...held.messages, message] },
      )
      void queryClient.invalidateQueries({ queryKey: agentKeys.chats })
      return id
    },
    onSuccess: (id) => {
      setDraft('')
      setLost(null)
      atEnd.current = true
      if (id !== chatId) setAgentPanel({ chatId: id })
    },
    onError: notice,
  })

  const refresh = () => queryClient.invalidateQueries({ queryKey: agentKeys.chats })
  const askAgain = useMutation({
    mutationFn: () => askAgentAgain(chatId ?? ''),
    onSuccess: () => {
      setLost(null)
      atEnd.current = true
      return refresh()
    },
    onError: notice,
  })
  const stop = useMutation({ mutationFn: () => stopAgentAnswer(chatId ?? ''), onSettled: refresh, onError: notice })

  // What is new is scrolled to, unless the user has scrolled up to read what came before.
  const shownText = isAnswering ? written.text : ''
  useEffect(() => {
    const box = scroller.current
    if (box !== null && atEnd.current) box.scrollTop = box.scrollHeight
  }, [messages.length, shownText, isAnswering])

  const canSend = draft.trim() !== '' && !isAnswering && !send.isPending && !(chatId !== null && chat.isPending)

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (canSend) send.mutate(draft)
  }

  const sendOnEnter = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    // Enter sends, and with Shift it begins a new line. While a character is being put together it is neither.
    if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
      event.preventDefault()
      if (canSend) send.mutate(draft)
    }
  }

  const company = provider === null ? 'its provider' : (providerCompanies[provider] ?? provider)

  // What the tools came to is kept in messages of its own, and shown with the calls it answers.
  const results = new Map(messages.flatMap((message) => message.results).map((result) => [result.callId, result]))

  // What the agent proposed, and what has become of each proposal. What was decided is shown with its proposal.
  const proposals = proposalsOf(messages)
  const last = messages.length === 0 ? undefined : messages[messages.length - 1]

  return (
    <>
      <div
        ref={scroller}
        className="agent-body"
        onScroll={(event) => {
          const box = event.currentTarget
          atEnd.current = box.scrollHeight - box.scrollTop - box.clientHeight < 40
        }}
      >
        {chatId !== null && chat.isPending && <Loading label="Loading the chat…" />}
        {chat.isError && !isGone && !isUnavailable && <ErrorNote error={chat.error} onRetry={() => void chat.refetch()} />}
        {messages.length === 0 && !(chatId !== null && chat.isPending) && !chat.isError && (
          <div className="agent-welcome">
            <p>
              Ask how something in a data warehouse or in this application works, have SQL drafted or looked over, or
              talk a task through.
            </p>
            <p className="muted">
              It can look at the reference data, data sources, transformations, and validations of this deployment
              for you, with the access you have, and propose changes to them, which are made only when you confirm
              them. How the deployment is set up it cannot see yet.
            </p>
          </div>
        )}

        <ol className="agent-messages" role="log" aria-label="The chat" aria-live="polite">
          {messages
            .filter((message) => message.role !== 'Tool' && message.decisions.length === 0)
            .map((message) => (
              <Message
                key={message.number}
                chatId={chatId ?? ''}
                message={message}
                results={results}
                proposals={proposals}
                isAnswering={isAnswering}
              />
            ))}
          {isAnswering && (
            <li className="agent-message from-agent">
              {shownText !== '' && <Markdown text={shownText} />}
              <p className="agent-writing" role="status">
                The agent is writing…
              </p>
            </li>
          )}
        </ol>

        {lost !== null && (
          <div className="note error" role="alert">
            <p>{lost}</p>
          </div>
        )}
        {chat.data?.awaitsAnswer && !isAnswering && (
          <div className="agent-again">
            {last?.role === 'User' && <span className="muted">This was not answered.</span>}
            <button type="button" className="button small" disabled={askAgain.isPending} onClick={() => askAgain.mutate()}>
              Ask again
            </button>
          </div>
        )}
        {askAgain.isError && <ErrorNote error={askAgain.error} />}
        {stop.isError && <ErrorNote error={stop.error} />}
      </div>

      <form className="agent-write" onSubmit={submit}>
        {send.isError && <ErrorNote error={send.error} />}
        <label className="visually-hidden" htmlFor={`${formId}-draft`}>
          Write to the agent
        </label>
        <textarea
          id={`${formId}-draft`}
          rows={3}
          value={draft}
          maxLength={maxAgentMessageLength}
          placeholder="Write to the agent. Enter sends, Shift+Enter begins a new line."
          aria-describedby={`${formId}-goes`}
          onChange={(event) => setDraft(event.target.value)}
          onKeyDown={sendOnEnter}
        />
        <div className="agent-write-foot">
          <span className="muted" id={`${formId}-goes`}>
            What you write is sent to {company}, which answers for the agent.
          </span>
          {isAnswering ? (
            <button type="button" className="button small" disabled={stop.isPending} onClick={() => stop.mutate()}>
              Stop
            </button>
          ) : (
            <button type="submit" className="button small primary" disabled={!canSend}>
              {send.isPending ? 'Sending…' : 'Send'}
            </button>
          )}
        </div>
      </form>
    </>
  )
}

interface MessageProps {
  chatId: string
  message: AgentChatMessage
  /** What the agent proposed in the chat, by the call that proposed it, with what has become of it. */
  proposals: Map<string, AgentProposalShown>
  /** What the tools of the chat came to, by the call each answers. */
  results: Map<string, AgentToolResult>
  /** Whether an answer is being written, so that a call with no result yet is one that is being made. */
  isAnswering: boolean
}

/**
 * One message of a chat: what the user wrote as they wrote it, or what the agent said, with the
 * tools it used and how it ended when that was not by itself.
 */
function Message({ chatId, message, results, proposals, isAnswering }: MessageProps) {
  if (message.role === 'User') {
    return (
      <li className="agent-message from-user">
        <span className="visually-hidden">You wrote: </span>
        {message.text}
      </li>
    )
  }

  return (
    <li className="agent-message from-agent">
      <span className="visually-hidden">The agent answered: </span>
      {message.text !== '' && <Markdown text={message.text} />}
      {message.calls.length > 0 && (
        <ul className="agent-calls" aria-label="What the agent used">
          {message.calls.map((call) => {
            const result = results.get(call.id)
            const proposal = proposals.get(call.id)
            if (proposal !== undefined) {
              return (
                <li key={call.id}>
                  <AgentProposalCard chatId={chatId} call={call} proposal={proposal} isAnswering={isAnswering} />
                </li>
              )
            }

            return (
              <li key={call.id}>
                <details>
                  <summary>
                    <span className="mono">{call.tool}</span>
                    {call.input !== '{}' && <span className="agent-call-input mono">{call.input}</span>}
                    <span className={result?.isError ? 'agent-call-state failed' : 'agent-call-state'}>
                      {result === undefined ? (isAnswering ? 'looking…' : 'not answered') : result.isError ? 'refused' : 'done'}
                    </span>
                  </summary>
                  {call.does !== null && <p className="muted">{call.does}</p>}
                  {/* SQL the agent tried is shown as it wrote it, which the line above cuts short and has on one line. */}
                  {sqlOf(call.input) !== null && <pre>{sqlOf(call.input)}</pre>}
                  {result !== undefined && (
                    <>
                      <pre>{result.content}</pre>
                      {result.isCut && <p className="muted">There was more. The agent was given all of it.</p>}
                    </>
                  )}
                </details>
              </li>
            )
          })}
        </ul>
      )}
      {message.end === 'CutOff' && <p className="agent-ended">The answer grew too long, and was cut off here.</p>}
      {message.end === 'Stopped' && (
        <p className="agent-ended">{message.text === '' ? 'The answer was stopped.' : 'The answer was stopped here.'}</p>
      )}
      {message.end === 'Declined' && (
        <div className="note warning" role="note">
          <p>The provider declined to answer. {message.explanation}</p>
        </div>
      )}
      {message.end === 'Failed' && (
        <div className="note error" role="note">
          <p>{message.explanation ?? 'The answer could not be had.'}</p>
        </div>
      )}
    </li>
  )
}
