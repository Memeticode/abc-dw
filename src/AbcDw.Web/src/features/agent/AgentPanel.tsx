import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useId, useRef, useState, type FormEvent, type KeyboardEvent } from 'react'
import { useLocation } from 'react-router'
import type { AgentModelChoice, AgentProviderKind } from '../../api/administration'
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
  setAgentChatMode,
  setAgentChatModel,
  startAgentChat,
  stopAgentAnswer,
  type AgentAvailability,
  type AgentChat,
  type AgentChatDetail,
  type AgentChatMessage,
  type AgentChatMode,
  type AgentToolResult,
} from '../../api/agent'
import { ApiError } from '../../api/client'
import { Dialog } from '../../components/Dialog'
import { ErrorNote, Loading } from '../../components/Feedback'
import {
  CloseIcon,
  DockBottomIcon,
  DockRightIcon,
  HistoryIcon,
  MagicIcon,
  PencilIcon,
  PlusIcon,
  SendIcon,
  StopIcon,
  TrashIcon,
} from '../../components/icons'
import { Markdown } from '../../components/Markdown'
import { formatMoment } from '../referenceData/values'
import { AgentChangeCard } from './AgentChange'
import { AgentProposalCard } from './AgentProposal'
import { changesMadeIn, isOfThePages } from './changes'
import { openPageOf } from './openPage'
import { setAgentPanel, useAgentPanel, usualStart, type AgentDockSide } from './panelState'
import { proposalsOf, type AgentProposalShown } from './proposals'
import { sqlOf } from './toolInput'

/** What a provider is called beside its models, where a chat can be given models of more than one. */
const providerNames: Record<AgentProviderKind, string> = { Claude: 'Claude', OpenAI: 'OpenAI' }

/** What a chat is called where it has no title yet. */
const untitled = 'Untitled chat'

/** What tells a model from every other, as the list to choose one from has it. The default model has none. */
const keyOf = (choice: AgentModelChoice | null) => (choice === null ? '' : `${choice.provider}:${choice.model}`)

interface AgentPanelProps {
  /** Who answers, and what a chat can be set to: its models, and whether auto mode. */
  availability: AgentAvailability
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
export function AgentPanel({ availability, side, canChooseSide }: AgentPanelProps) {
  const { chatId } = useAgentPanel()
  const [listing, setListing] = useState(false)
  const headingId = useId()

  // The head says which chat is open, by the title the list has for it.
  const chats = useQuery({ queryKey: agentKeys.chats, queryFn: getAgentChats })
  const title = chatId === null ? 'New chat' : (chats.data?.find((chat) => chat.id === chatId)?.title ?? untitled)

  // A new chat that is asked for is started as any is, whatever was chosen for the one before.
  const startNew = () => {
    setAgentPanel({ chatId: null, starting: usualStart })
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
          allowsAuto={availability.allowsAuto}
          onOpen={(id) => {
            setAgentPanel({ chatId: id })
            setListing(false)
          }}
          onRetry={() => void chats.refetch()}
        />
      ) : (
        // A chat is read and followed from the start whenever another is opened.
        <Conversation key={chatId ?? 'new'} chatId={chatId} availability={availability} />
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
  /** Whether a chat can be in auto mode here, so that one that is says so. */
  allowsAuto: boolean
  onOpen: (id: string) => void
  onRetry: () => void
}

/**
 * The user's chats, the one that was last added to first: each opens, takes another title, and
 * is deleted here. One that is in auto mode is marked.
 */
function ChatList({ chats, error, openId, allowsAuto, onOpen, onRetry }: ChatListProps) {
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
                    {allowsAuto && chat.mode === 'Auto' && <span className="badge warn">Auto</span>}{' '}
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
 * write in, with the mode the chat is in and the model that answers it beside it. A chat that
 * is not started yet is started by what is first written in it, with what was chosen for it.
 * What is written is sent with the page that is open beside the panel, so that the agent knows
 * what "this table" is. The chat shows nothing of that.
 *
 * The answer is written by the host whether or not this is shown. So what is shown of it is
 * what the host tells from where the answer is now: a page that is loaded again in the middle
 * of an answer has what there is so far at once, and then the rest.
 */
function Conversation({ chatId, availability }: { chatId: string | null; availability: AgentAvailability }) {
  const queryClient = useQueryClient()
  const notice = useNoticeOfUnavailability()
  const formId = useId()
  const { pathname, search } = useLocation()
  const [draft, setDraft] = useState('')
  const [written, setWritten] = useState<Written>({ following: 0, text: '' })
  const [lost, setLost] = useState<string | null>(null)
  /** What a chat that is not started yet is started with, as it was chosen beside the box to write in. It is kept while the panel is closed. */
  const { starting: chosen } = useAgentPanel()
  /** Whether the user is being asked if the chat is to be in auto mode, which they are each time. */
  const [askingForAuto, setAskingForAuto] = useState(false)
  const followings = useRef(0)
  /** A chat that was started for a message that was then not taken, which the next try writes to. */
  const started = useRef<AgentChat | null>(null)
  /** How many changes the agent had made itself when the pages were last told to read again, or null before the chat is read. */
  const changesSeen = useRef<number | null>(null)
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
  const isRead = chat.data !== undefined

  // The mode and the model are the chat's, and for a chat that is not started yet what was chosen for it.
  // A chat that is set to auto where auto is not allowed is in manual mode, and is shown as that.
  const { models, allowsAuto } = availability
  const isOffered = (choice: AgentModelChoice) => models.some((each) => keyOf(each) === keyOf(choice))
  const isAuto = allowsAuto && (chatId === null ? chosen.mode : chat.data?.mode) === 'Auto'
  const model = chatId === null ? (chosen.model !== null && isOffered(chosen.model) ? chosen.model : null) : (chat.data?.model ?? null)
  const isModelGone = model !== null && !isOffered(model)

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
      (title) => {
        // The chat was given a name: it is called that at once, here and in the list, which is then read again
        // so that a reading of it that began before the name was there does not bring the old title back.
        queryClient.setQueryData<AgentChatDetail>(agentKeys.chat(chatId), (held) => (held === undefined ? held : { ...held, title }))
        queryClient.setQueryData<AgentChat[]>(agentKeys.chats, (held) =>
          held?.map((each) => (each.id === chatId ? { ...each, title } : each)),
        )
        void queryClient.invalidateQueries({ queryKey: agentKeys.chats })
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

  // A change the agent made itself changed what the pages beside the chat show, so they read it
  // again. What a chat held when it was opened was made before the pages were read.
  const changesMade = changesMadeIn(messages)
  useEffect(() => {
    if (!isRead) return
    if (changesSeen.current !== null && changesMade > changesSeen.current) {
      void queryClient.invalidateQueries({ predicate: isOfThePages })
    }

    changesSeen.current = Math.max(changesSeen.current ?? 0, changesMade)
  }, [isRead, changesMade, queryClient])

  /**
   * What is refused may be refused for what the deployment no longer offers: the agent itself,
   * the model of the chat, or auto mode. So what it offers is asked again, and shown as it is.
   */
  const refused = (error: unknown) => {
    if (error instanceof ApiError && error.status === 409) {
      void queryClient.invalidateQueries({ queryKey: agentKeys.availability })
    }
  }

  /** The chat that what is written first goes to: started with what was chosen for it, or given that where an earlier try started it. */
  const begin = async () => {
    const mode: AgentChatMode = isAuto ? 'Auto' : 'Manual'
    let begun = started.current ?? (started.current = await startAgentChat({ mode, model }))
    if (begun.mode !== mode) begun = started.current = await setAgentChatMode(begun.id, mode)
    if (keyOf(begun.model) !== keyOf(model)) begun = started.current = await setAgentChatModel(begun.id, model)
    return begun
  }

  const send = useMutation({
    mutationFn: async (text: string) => {
      // The page is the one that was open when this was sent, whatever is opened while it is on its way.
      const page = openPageOf(pathname, search)
      const begun = chatId === null ? await begin() : null
      const id = begun?.id ?? chatId ?? ''
      const message = await sendAgentMessage(id, text, page)
      queryClient.setQueryData<AgentChatDetail>(agentKeys.chat(id), (held) =>
        held !== undefined
          ? { ...held, isAnswering: true, awaitsAnswer: false, messages: [...held.messages, message] }
          : begun !== null
            ? // A chat that was just started is shown as what is known of it, until it is read.
              { ...begun, isAnswering: true, awaitsAnswer: false, messages: [message] }
            : held,
      )
      void queryClient.invalidateQueries({ queryKey: agentKeys.chats })
      return id
    },
    onSuccess: (id) => {
      setDraft('')
      setLost(null)
      atEnd.current = true
      // The chat is started, so what was chosen for it is the chat's now, and the next one starts as any does.
      if (id !== chatId) setAgentPanel({ chatId: id, starting: usualStart })
    },
    onError: refused,
  })

  const refresh = () => queryClient.invalidateQueries({ queryKey: agentKeys.chats })
  const askAgain = useMutation({
    mutationFn: () => askAgentAgain(chatId ?? ''),
    onSuccess: () => {
      setLost(null)
      atEnd.current = true
      return refresh()
    },
    onError: refused,
  })
  const stop = useMutation({ mutationFn: () => stopAgentAnswer(chatId ?? ''), onSettled: refresh, onError: notice })

  /** The chat is as it was set: shown so at once, here and in the list of chats. */
  const set = (to: AgentChat) => {
    queryClient.setQueryData<AgentChatDetail>(agentKeys.chat(to.id), (held) =>
      held === undefined ? held : { ...held, mode: to.mode, model: to.model },
    )
    queryClient.setQueryData<AgentChat[]>(agentKeys.chats, (held) =>
      held?.map((each) => (each.id === to.id ? { ...each, mode: to.mode, model: to.model } : each)),
    )
  }
  const setMode = useMutation({
    mutationFn: (mode: AgentChatMode) => setAgentChatMode(chatId ?? '', mode),
    onSuccess: set,
    onError: refused,
  })
  const setModel = useMutation({
    mutationFn: (to: AgentModelChoice | null) => setAgentChatModel(chatId ?? '', to),
    onSuccess: set,
    onError: refused,
  })

  /** A chat that is there is set at once. One that is not started yet is started with what is chosen. */
  const chooseMode = (mode: AgentChatMode) => {
    if (chatId === null) setAgentPanel({ starting: { ...chosen, mode } })
    else setMode.mutate(mode)
  }
  const chooseModel = (to: AgentModelChoice | null) => {
    if (chatId === null) setAgentPanel({ starting: { ...chosen, model: to } })
    else setModel.mutate(to)
  }

  // The model is chosen in two steps: who answers, and then with which of their models. The
  // default model is one of them and is marked, and choosing it is choosing none: the chat
  // then goes on being answered by whatever the default is.
  const usual = availability.default
  const answering = model ?? usual
  const isUsual = (choice: AgentModelChoice) => usual !== null && keyOf(choice) === keyOf(usual)
  const chooseAmong = (choice: AgentModelChoice) => chooseModel(isUsual(choice) ? null : choice)
  const offered = [...new Set(models.map((each) => each.provider))]
  const isProviderGone = answering !== null && !offered.includes(answering.provider)
  const providersShown = isProviderGone ? [...offered, answering.provider] : offered
  const modelsShown = answering === null ? [] : models.filter((each) => each.provider === answering.provider)
  const chooseProvider = (provider: AgentProviderKind) => {
    // A provider is chosen with one of its models: the default where it is theirs, and their first otherwise.
    const theirs = models.filter((each) => each.provider === provider)
    const first = theirs.find(isUsual) ?? theirs[0]
    if (first !== undefined) chooseAmong(first)
  }

  // What is new is scrolled to, unless the user has scrolled up to read what came before.
  const shownText = isAnswering ? written.text : ''
  useEffect(() => {
    const box = scroller.current
    if (box !== null && atEnd.current) box.scrollTop = box.scrollHeight
  }, [messages.length, shownText, isAnswering, isModelGone])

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

  // A model is called by its name, and by its provider too where the models are not all of one.
  const named = model === null ? models : [...models, model]
  const severalProviders = new Set([...named, ...(availability.default === null ? [] : [availability.default])].map((each) => each.provider)).size > 1
  const nameOf = (choice: AgentModelChoice) =>
    severalProviders ? `${choice.model} of ${providerNames[choice.provider] ?? choice.provider}` : choice.model

  // The mode is chosen where auto is allowed, and the model where there is more than one, or the chat has one that is gone.
  const choosesModel = models.length > 1 || isModelGone
  const isUnread = chatId !== null && !isRead

  // What the tools came to is kept in messages of its own, and shown with the calls it answers.
  const results = new Map(messages.flatMap((message) => message.results).map((result) => [result.callId, result]))

  // What the agent proposed, and what has become of each proposal. What was decided is shown with its proposal.
  const proposals = proposalsOf(messages)

  // What the agent was told of the chat's mode is as if it were not there, for what the chat ends with.
  const last = messages.findLast((message) => message.mode === null)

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
              for you, with the access you have, and{' '}
              {isAuto
                ? 'change them. This chat is in auto mode, so it makes each change at once, under your name, without asking you first.'
                : 'propose changes to them, which are made only when you confirm them.'}{' '}
              How the deployment is set up it cannot see yet.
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
        {isModelGone && (
          <div className="note warning" role="note">
            <p>
              This chat is answered by the model {nameOf(model)}, which is no longer offered here. Choose another model
              for it, over the box you write in, before you write on.
            </p>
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
        {setMode.isError && <ErrorNote error={setMode.error} />}
        {setModel.isError && <ErrorNote error={setModel.error} />}
        {(allowsAuto || choosesModel) && (
          <div className="agent-choices">
            {allowsAuto && (
              <span className="agent-choice">
                <label htmlFor={`${formId}-mode`}>Mode</label>
                <select
                  id={`${formId}-mode`}
                  value={isAuto ? 'Auto' : 'Manual'}
                  disabled={isUnread || setMode.isPending}
                  onChange={(event) => {
                    // Auto is asked about first, each time. Back to manual takes nothing that was not given.
                    if (event.target.value === 'Auto') setAskingForAuto(true)
                    else chooseMode('Manual')
                  }}
                >
                  <option value="Manual">Manual</option>
                  <option value="Auto">Auto</option>
                </select>
              </span>
            )}
            {choosesModel && providersShown.length > 1 && (
              <span className="agent-choice">
                <label htmlFor={`${formId}-provider`}>Provider</label>
                <select
                  id={`${formId}-provider`}
                  value={answering?.provider ?? ''}
                  disabled={isUnread || setModel.isPending}
                  onChange={(event) => chooseProvider(event.target.value as AgentProviderKind)}
                >
                  {providersShown.map((each) => (
                    <option key={each} value={each}>
                      {providerNames[each] ?? each}
                      {isProviderGone && each === answering?.provider ? ' (no longer offered)' : ''}
                    </option>
                  ))}
                </select>
              </span>
            )}
            {choosesModel && answering !== null && (
              <span className="agent-choice">
                <label htmlFor={`${formId}-model`}>Model</label>
                <select
                  id={`${formId}-model`}
                  value={answering.model}
                  disabled={isUnread || setModel.isPending}
                  onChange={(event) => chooseAmong({ provider: answering.provider, model: event.target.value })}
                >
                  {modelsShown.map((each) => (
                    <option key={each.model} value={each.model}>
                      {each.model}
                      {isUsual(each) ? ' (default)' : ''}
                    </option>
                  ))}
                  {isModelGone && <option value={answering.model}>{answering.model} (no longer offered)</option>}
                </select>
              </span>
            )}
          </div>
        )}
        <label className="visually-hidden" htmlFor={`${formId}-draft`}>
          Write to the agent
        </label>
        <div className="agent-write-row">
          <textarea
            id={`${formId}-draft`}
            rows={3}
            value={draft}
            maxLength={maxAgentMessageLength}
            placeholder="Write to the agent. Enter sends, Shift+Enter begins a new line."
            onChange={(event) => setDraft(event.target.value)}
            onKeyDown={sendOnEnter}
          />
          {isAnswering ? (
            <button
              type="button"
              className="button agent-send"
              aria-label="Stop"
              title="Stop the answer"
              disabled={stop.isPending}
              onClick={() => stop.mutate()}
            >
              <StopIcon />
            </button>
          ) : (
            <button
              type="submit"
              className="button primary agent-send"
              aria-label={send.isPending ? 'Sending…' : 'Send'}
              title="Send"
              disabled={!canSend}
            >
              <SendIcon />
            </button>
          )}
        </div>
      </form>

      {askingForAuto && (
        <Dialog title="Switch this chat to auto mode" onClose={() => setAskingForAuto(false)}>
          <div className="dialog-body">
            <p>
              In auto mode the agent makes every change it decides on at once, under your name, without asking you
              first. That includes a change that removes something or clears a table.
            </p>
            <p>You can switch the chat back to manual mode at any time. From then on each change is put to you before it is made.</p>
          </div>
          <footer className="dialog-footer">
            <button type="button" className="button" onClick={() => setAskingForAuto(false)}>
              Cancel
            </button>
            <button
              type="button"
              className="button primary"
              onClick={() => {
                setAskingForAuto(false)
                chooseMode('Auto')
              }}
            >
              Switch to auto mode
            </button>
          </footer>
        </Dialog>
      )}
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
 * tools it used and how it ended when that was not by itself. What the agent was told of the
 * chat's mode is a line between the messages, since nobody wrote it.
 */
function Message({ chatId, message, results, proposals, isAnswering }: MessageProps) {
  if (message.mode !== null) {
    return (
      <li className="agent-mode-note">
        The agent was told that this chat is in {message.mode === 'Auto' ? 'auto' : 'manual'} mode.
      </li>
    )
  }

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
            if (result?.isChange) {
              return (
                <li key={call.id}>
                  <AgentChangeCard call={call} result={result} />
                </li>
              )
            }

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
