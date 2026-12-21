import { api, ApiError } from './client'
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

/** One message of a chat: what the user wrote, or an answer of the agent. */
export interface AgentChatMessage {
  number: number
  role: 'User' | 'Agent'
  /** What it says, which for an answer is Markdown. Empty for an answer that ended before anything of it was written. */
  text: string
  addedAt: string
  /** How an answer ended. Null for what the user wrote. */
  end: AgentAnswerEnd | null
  /** What was said of why an answer was declined or failed. */
  explanation: string | null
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

/**
 * Follows the answer that is being written in a chat: what there is of it so far, then each
 * piece as it comes, and last how it ended. Where no answer is being written it ends at once.
 * It is done when the answer has ended, and fails when the events could not be had or broke
 * off before they said so.
 *
 * @param told Called with each piece of the answer's text, in order.
 * @param stopped Ends the following. The answer is written on all the same.
 */
export async function followAgentAnswer(
  id: string,
  told: (piece: string) => void,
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
      } else if (kind === 'done' && data !== undefined) {
        void reader.cancel()
        return JSON.parse(data) as AgentAnswerEnded
      }
    }
  }
}
