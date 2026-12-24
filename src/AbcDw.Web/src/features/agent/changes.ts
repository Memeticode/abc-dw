import { agentKeys, type AgentChatMessage } from '../../api/agent'

// What the agent changes with its tools, as the panel deals with it: whether confirmed by the
// chat's user or made by the agent itself in auto mode.

/** Whether an answer that is kept is one of the pages', which a change can have made stale: not the agent's own, and not a preview. */
export const isOfThePages = (query: { queryKey: readonly unknown[] }) =>
  query.queryKey[0] !== agentKeys.chats[0] && query.queryKey[0] !== 'preview' && query.queryKey[0] !== 'agent-proposal-preview'

/** Whether a tool takes something away, by its name, so that its change is shown as one to be careful with. */
export const takesAway = (tool: string) => ['drop', 'delete', 'remove'].some((word) => tool.includes(word))

/** How many changes the agent made itself in the messages of a chat. */
export const changesMadeIn = (messages: AgentChatMessage[]) =>
  messages.reduce((made, message) => made + message.results.filter((result) => result.isChange).length, 0)

/** What the deployment said of a change the agent made itself, as far as the result of the call says it. */
export interface AgentChangeMade {
  /** The steps the change was made of, where the deployment lays them out. */
  did: string[]
  /** What the change cost beyond what was asked for, such as a table that was cleared. */
  warnings: string[]
  /** How many rows an import was given, added, changed, left as they were, and removed, where the change is one. */
  rows: { given: number; added: number; changed: number; unchanged: number; removed: number } | null
}

const texts = (listed: unknown) => (Array.isArray(listed) ? listed.filter((each): each is string => typeof each === 'string') : [])

/**
 * Reads what the result of a call says of the change it made. A result that is cut short, or
 * is not what a change answers with, says nothing more than that the change was made.
 */
export function changeMadeOf(content: string): AgentChangeMade {
  let said: Record<string, unknown> = {}
  try {
    const read: unknown = JSON.parse(content)
    if (typeof read === 'object' && read !== null && !Array.isArray(read)) said = read as Record<string, unknown>
  } catch {
    // Cut short, so no longer JSON.
  }

  const counts = [said.rows, said.added, said.changed, said.unchanged, said.removed]
  const [given, added, changed, unchanged, removed] = counts.map((count) => (typeof count === 'number' ? count : null))
  return {
    did: texts(said.did),
    warnings: texts(said.warnings),
    rows:
      given === null || added === null || changed === null || unchanged === null || removed === null
        ? null
        : { given, added, changed, unchanged, removed },
  }
}
