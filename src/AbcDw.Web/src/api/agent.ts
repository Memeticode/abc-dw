import { api, ApiError } from './client'
import type { Preview } from './preview'
import type { AgentProviderKind } from './administration'

// The endpoints for the chats a user has with the deployment's agent, with the shapes they return.

/** Whether the deployment's agent can be chatted with right now, and which provider answers. */
export interface AgentAvailability {
  isAvailable: boolean
  /** Who answers, so that whoever chats knows where what they write goes. Null when the agent is not available. */
  provider: AgentProviderKind | null
}

/** A chat, without its messages. */
export interface AgentChat {
  id: string
  /** What the chat is called, or null for one that has no title yet. */
  title: string | null
  createdAt: string
  changedAt: string
  /** Whether an answer of the agent is being written in it right now. */
  isAnswering: boolean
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
  /** Whether the tool changes something, so that its use is a proposal for the user to decide, and nothing that was done. */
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

/**
 * One message of a chat: what the user wrote, what the agent said, or what the tools it used
 * came to, which follows the message that used them.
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

/** Starts a chat with no messages. Without a title, it is called by how its first message begins. */
export const startAgentChat = (title?: string) => api.post<AgentChat>('/agent/chats', { title })

export const getAgentChat = (id: string) => api.get<AgentChatDetail>(chatPath(id))

/** Gives a chat another title. An empty one takes the title away. */
export const renameAgentChat = (id: string, title: string) => api.patch<AgentChat>(chatPath(id), { title })

export const deleteAgentChat = (id: string) => api.delete<void>(chatPath(id))

/**
 * Adds what the user wrote to a chat and has it answered. The server answers at once, with
 * the message as the chat holds it: the answer is written after, and told at the chat's events.
 */
export const sendAgentMessage = (id: string, text: string) =>
  api.post<AgentChatMessage>(`${chatPath(id)}/messages`, { text })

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
 * @param stopped Ends the following. The answer is written on all the same.
 */
export async function followAgentAnswer(
  id: string,
  told: (piece: string) => void,
  kept: (message: AgentChatMessage) => void,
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
      } else if (kind === 'done' && data !== undefined) {
        void reader.cancel()
        return JSON.parse(data) as AgentAnswerEnded
      }
    }
  }
}
