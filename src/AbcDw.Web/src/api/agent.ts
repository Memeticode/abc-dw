import { api, ApiError } from './client'
import type { Preview } from './preview'
import type { AgentModelChoice, AgentProviderKind } from './administration'

// The endpoints for the chats a user has with the deployment's agent, with the shapes they return.

/**
 * How a chat stands to the changes the agent makes with its tools: in `Manual` each is put to
 * the chat's user as a proposal, which they confirm or dismiss, and in `Auto` the agent makes
 * each at once, as that user, without asking.
 */
export type AgentChatMode = 'Manual' | 'Auto'

/** Whether the deployment's agent can be chatted with right now, who answers, and what a chat can be set to. */
export interface AgentAvailability {
  isAvailable: boolean
  /** Who answers a chat that names no model. Null when the agent is not available. */
  provider: AgentProviderKind | null
  /** The model that answers a chat that names none. Null when the agent is not available. */
  default: AgentModelChoice | null
  /** The models a chat can be given, in the order they are shown. */
  models: AgentModelChoice[]
  /** Whether whoever asks may set a chat to auto mode: the deployment allows it, and their role lets them change things. */
  allowsAuto: boolean
}

/** A chat, without its messages. */
export interface AgentChat {
  id: string
  /**
   * What the chat is called, or null for one that has no title yet. A chat is called by how its
   * first message begins until the deployment has a name for it, which is a few words on what it
   * is about, or its user gives it a title.
   */
  title: string | null
  createdAt: string
  changedAt: string
  /** Whether an answer of the agent is being written in it right now. */
  isAnswering: boolean
  /** The mode its user set it to. A chat set to auto is in manual mode all the same while auto is not allowed. */
  mode: AgentChatMode
  /** The model its user chose to answer it, or null for a chat the deployment's default model answers. */
  model: AgentModelChoice | null
}

/** How an answer ended. */
export type AgentAnswerEnd = 'Finished' | 'CallsTools' | 'CutOff' | 'Declined' | 'Stopped' | 'Failed'

/** A tool the agent used. */
export interface AgentToolCall {
  /** What tells the call from every other of its chat, by which its result names it. */
  id: string
  /** The name of the tool: one of the deployment's, or `list_tools` where the agent looked at what it can do. */
  tool: string
  /** What the tool does, in a line, or null for one that is not known. */
  does: string | null
  /** What the tool was given, as JSON. */
  input: string
  /** Whether the tool changes something. Its result says whether its use was put to the user as a proposal, or made. */
  changes: boolean
  /**
   * What the deployment can say of a proposal before it is confirmed: `Plan` for the steps the
   * change is made of, `Import` for how many rows it would add, change, and remove, and `None`
   * where it can say nothing. Null for a tool that changes nothing.
   */
  preview: 'Plan' | 'Import' | 'None' | null
  /** Whether the deployment keeps why the change is made, so that whoever confirms it is asked. */
  keepsWhy: boolean
}

/** What a tool the agent used came to. */
export interface AgentToolResult {
  callId: string
  /** Whether the tool could not be used as the agent asked. */
  isError: boolean
  /** What the deployment answered, or what was wrong: the beginning of it, where it is long. */
  content: string
  /** Whether there was more than is given here. The agent was given all of it. */
  isCut: boolean
  /** Whether the tool was not run because it changes something, and its use was put to the user as a proposal. */
  isProposal: boolean
  /** Whether the tool changed something: the chat was in auto mode, and the change was made at once, as the user. */
  isChange: boolean
}

/** What the user decided of a change the agent proposed, and what came of it. */
export interface AgentDecision {
  /** The call of the agent that proposed the change. */
  callId: string
  tool: string
  decision: 'Confirmed' | 'Dismissed'
  /** Whether the change was confirmed and the deployment refused to make it. */
  isError: boolean
  /** What the deployment answered when the change was made, or why it refused. */
  content: string
}

/** What an import of rows that the agent proposed would do, or what keeps it from being made. */
export interface AgentImportPreview {
  rows: number
  added: number
  changed: number
  unchanged: number
  removed: number
  problems: { line: number | null; column: string | null; message: string }[]
}

/** A page of the application that a user had open as they wrote a message, which the agent was told with it. The chat does not show it. */
export interface AgentOpenPage {
  /** The address of the page within the application, such as `/data-transformation/transformations/orders?tab=rows`. */
  address: string
  /** What the page is called, such as `orders · Rows · Data Transformation`. */
  title: string
}

/**
 * One message of a chat: what the user wrote, what the agent said, or what the tools it used
 * came to, which follows the message that used them. A message of the user with `decisions`
 * or a `mode` is nothing they wrote: it is what the agent was told of what they decided, or of
 * the mode the chat is in.
 */
export interface AgentChatMessage {
  number: number
  role: 'User' | 'Agent' | 'Tool'
  /** What it says, which for the agent is Markdown. Empty for an answer that ended before anything of it was written. */
  text: string
  addedAt: string
  /** How what the agent said ended: `CallsTools` for a message that used tools. Null for every other message. */
  end: AgentAnswerEnd | null
  /** What was said of why an answer was declined or failed. */
  explanation: string | null
  /** The tools the agent used in this message. */
  calls: AgentToolCall[]
  /** What the tools of the message before came to. */
  results: AgentToolResult[]
  /** What the user decided of changes the agent proposed, in a message of the user that is nothing they wrote. */
  decisions: AgentDecision[]
  /** The mode the agent was told the chat is in from here on, in a message of the user that is nothing they wrote. Null for every other message. */
  mode: AgentChatMode | null
  /** The page the user had open as they wrote the message. Null where it is not known, and for every other message. */
  page: AgentOpenPage | null
}

/** A chat with its messages. */
export interface AgentChatDetail extends AgentChat {
  /** Whether an answer can be asked for again without writing anything more. */
  awaitsAnswer: boolean
  messages: AgentChatMessage[]
}

/** How an answer that was being written ended, as the events of its chat tell it last. */
export interface AgentAnswerEnded {
  /** The answer as the chat holds it now, or null when nothing was kept or nothing was being written. */
  message: AgentChatMessage | null
  /** Why nothing was kept of an answer that was being written. */
  failure: string | null
}

/** The longest title a chat can have. */
export const maxAgentChatTitleLength = 100

/** The most a user can write in one message, in characters. */
export const maxAgentMessageLength = 50_000

/** The keys under which answers are cached. */
export const agentKeys = {
  availability: ['agent', 'availability'] as const,
  chats: ['agent', 'chats'] as const,
  chat: (id: string) => ['agent', 'chats', id] as const,
}

/** Whether an error says that the agent cannot be chatted with right now, which is no fault of the chat. */
export function isAgentNotAvailable(error: unknown): error is ApiError {
  return error instanceof ApiError && error.code === 'agent-not-available'
}

const chatPath = (id: string) => `/agent/chats/${encodeURIComponent(id)}`

export const getAgentAvailability = () => api.get<AgentAvailability>('/agent')

export const getAgentChats = () => api.get<AgentChat[]>('/agent/chats')

/** What a chat is started with. What is left out is as the deployment has it. */
export interface AgentChatStart {
  /** What the chat is called. Without one, it is called by how its first message begins. */
  title?: string
  /** The mode it starts in, which is manual unless this says otherwise. */
  mode?: AgentChatMode
  /** The model that answers it, or null for the deployment's default model. */
  model?: AgentModelChoice | null
}

/** Starts a chat with no messages. It is refused where it names a model the deployment does not allow, or auto mode where that is not allowed. */
export const startAgentChat = ({ title, mode, model }: AgentChatStart = {}) =>
  api.post<AgentChat>('/agent/chats', { title, mode, provider: model?.provider, model: model?.model })

export const getAgentChat = (id: string) => api.get<AgentChatDetail>(chatPath(id))

/** Gives a chat another title. An empty one takes the title away. */
export const renameAgentChat = (id: string, title: string) => api.patch<AgentChat>(chatPath(id), { title })

/**
 * Sets a chat to a mode, which holds from the agent's next change, also in an answer that is
 * being written. Auto is refused where the deployment does not allow it, or the user's role may change nothing.
 */
export const setAgentChatMode = (id: string, mode: AgentChatMode) => api.put<AgentChat>(`${chatPath(id)}/mode`, { mode })

/**
 * Says which model answers a chat from its next answer on, or with null that the deployment's
 * default model does. A model the deployment does not allow is refused.
 */
export const setAgentChatModel = (id: string, model: AgentModelChoice | null) =>
  api.put<AgentChat>(`${chatPath(id)}/model`, model === null ? {} : { provider: model.provider, model: model.model })

export const deleteAgentChat = (id: string) => api.delete<void>(chatPath(id))

/**
 * Adds what the user wrote to a chat and has it answered. The server answers at once, with
 * the message as the chat holds it: the answer is written after, and told at the chat's events.
 *
 * @param page The page the user has open as they write, which the agent is told with what
 * they wrote, or null where there is none to tell.
 */
export const sendAgentMessage = (id: string, text: string, page: AgentOpenPage | null = null) =>
  api.post<AgentChatMessage>(`${chatPath(id)}/messages`, { text, page: page ?? undefined })

/** Asks again for the answer of a chat that waits for one, without anything more being written. */
export const askAgentAgain = (id: string) => api.post<void>(`${chatPath(id)}/answer`)

/** Stops the answer that is being written in a chat, and answers once what there was of it has been kept. */
export const stopAgentAnswer = (id: string) => api.post<void>(`${chatPath(id)}/stop`)

const proposalPath = (id: string, callId: string) => `${chatPath(id)}/proposals/${encodeURIComponent(callId)}`

/** Asks what a change the agent proposed would do, step by step, without making it. */
export const previewAgentProposal = (id: string, callId: string) =>
  api.post<Preview>(`${proposalPath(id, callId)}?preview=true`)

/** Asks what an import of rows the agent proposed would do, without making it. */
export const previewAgentImport = (id: string, callId: string) =>
  api.post<AgentImportPreview>(`${proposalPath(id, callId)}?preview=true`)

/**
 * Confirms a change the agent proposed: it is made as the user's own request, and the agent
 * goes on with what came of it. Answers with what was decided, as the chat holds it, which
 * says so when the deployment refused to make the change. `acceptWarnings` says that what the
 * preview warned of, such as tables that are cleared, was shown to the user and accepted.
 */
export const confirmAgentProposal = (id: string, callId: string, why = '', acceptWarnings = false) =>
  api.post<AgentChatMessage>(proposalPath(id, callId), {
    comment: why.trim() === '' ? undefined : why,
    acceptWarnings: acceptWarnings ? true : undefined,
  })

/** Dismisses a change the agent proposed. Nothing is changed, and the agent goes on knowing that. */
export const dismissAgentProposal = (id: string, callId: string) =>
  api.post<AgentChatMessage>(`${proposalPath(id, callId)}/dismiss`)

/**
 * Follows the answer that is being written in a chat: what there is so far of what the agent
 * is saying, then each piece as it comes and each message as it is kept, and last how the
 * answer ended. Where no answer is being written it ends at once. It is done when the answer
 * has ended, and fails when the events could not be had or broke off before they said so.
 *
 * @param told Called with each piece of what the agent is saying, in order.
 * @param kept Called with each message of the answer as the chat keeps it: what the agent
 * said, or what its tools came to. What is told after it belongs to the next message.
 * @param named Called with the name the chat was given while the answer is written, when it is given one.
 * @param stopped Ends the following. The answer is written on all the same.
 */
export async function followAgentAnswer(
  id: string,
  told: (piece: string) => void,
  kept: (message: AgentChatMessage) => void,
  named: (title: string) => void,
  stopped: AbortSignal,
): Promise<AgentAnswerEnded> {
  const response = await fetch(`/api${chatPath(id)}/events`, { signal: stopped, headers: { Accept: 'text/event-stream' } })
  if (!response.ok || response.body === null) {
    const problem = (await response.json().catch(() => ({}))) as { detail?: string; code?: string }
    throw new ApiError(
      response.status,
      problem.detail ?? `The answer cannot be followed (${response.status}).`,
      typeof problem.code === 'string' ? problem.code : null,
    )
  }

  // An event is a few lines that end with an empty one: what kind it is, and its data, which is JSON on one line.
  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader()
  let unread = ''
  for (;;) {
    const { value, done } = await reader.read()
    if (done) {
      throw new ApiError(0, 'The answer stopped being told before it had ended.')
    }

    unread += value
    for (let end = unread.indexOf('\n\n'); end >= 0; end = unread.indexOf('\n\n')) {
      const lines = unread.slice(0, end).split('\n')
      unread = unread.slice(end + 2)
      const kind = lines.find((line) => line.startsWith('event: '))?.slice('event: '.length)
      const data = lines.find((line) => line.startsWith('data: '))?.slice('data: '.length)
      if (kind === 'text' && data !== undefined) {
        told((JSON.parse(data) as { text: string }).text)
      } else if (kind === 'message' && data !== undefined) {
        kept(JSON.parse(data) as AgentChatMessage)
      } else if (kind === 'title' && data !== undefined) {
        named((JSON.parse(data) as { title: string }).title)
      } else if (kind === 'done' && data !== undefined) {
        void reader.cancel()
        return JSON.parse(data) as AgentAnswerEnded
      }
    }
  }
}
