import type { AgentChatMessage, AgentDecision } from '../../api/agent'

// What becomes of the changes the agent proposes in a chat, as the panel shows it.

/** What has become of a change the agent proposed. */
export type AgentProposalState = 'Open' | 'Made' | 'Refused' | 'Dismissed' | 'Lapsed'

/** A change the agent proposed, as the chat shows it: what has become of it, and what was decided. */
export interface AgentProposalShown {
  state: AgentProposalState
  decision: AgentDecision | null
}

/**
 * The proposals of a chat, by the call that made each, with what has become of it: open until
 * its user decides it, or writes something else, after which it has lapsed. What the agent
 * was told of the chat's mode is nothing its user wrote, and leaves a proposal open. The
 * server holds a proposal to the same, whatever is shown here.
 */
export function proposalsOf(messages: AgentChatMessage[]): Map<string, AgentProposalShown> {
  const proposals = new Map<string, AgentProposalShown>()
  for (const message of messages) {
    if (message.role === 'Tool') {
      for (const result of message.results) {
        if (result.isProposal) proposals.set(result.callId, { state: 'Open', decision: null })
      }
    } else if (message.role === 'User' && message.decisions.length > 0) {
      for (const decision of message.decisions) {
        if (proposals.has(decision.callId)) {
          proposals.set(decision.callId, {
            state: decision.decision === 'Dismissed' ? 'Dismissed' : decision.isError ? 'Refused' : 'Made',
            decision,
          })
        }
      }
    } else if (message.role === 'User' && message.mode === null) {
      for (const [callId, proposal] of proposals) {
        if (proposal.state === 'Open') proposals.set(callId, { state: 'Lapsed', decision: null })
      }
    }
  }

  return proposals
}
