import type { AgentToolCall, AgentToolResult } from '../../api/agent'
import { changeMadeOf, takesAway } from './changes'
import { laidOut } from './toolInput'

interface AgentChangeCardProps {
  call: AgentToolCall
  /** What the call came to, which says that the change was made. */
  result: AgentToolResult
}

/**
 * A change the agent made itself, in a chat in auto mode: what the change is, as a proposal
 * says it, and what the deployment did for it. Nothing is decided here, since it is made
 * already, under the name of the chat's user.
 */
export function AgentChangeCard({ call, result }: AgentChangeCardProps) {
  const made = changeMadeOf(result.content)

  return (
    <div
      className={`agent-proposal automatic${takesAway(call.tool) ? ' dangerous' : ''}`}
      role="group"
      aria-label={`Made automatically: ${call.tool}`}
    >
      <p className="agent-proposal-what">
        <strong>Made automatically</strong>
        <span className="mono">{call.tool}</span>
      </p>
      {call.does !== null && <p>{call.does}</p>}
      <pre>{laidOut(call.input)}</pre>

      {made.did.length > 0 && (
        <>
          <p>What it did:</p>
          <ol className="agent-change-did">
            {made.did.map((step, at) => (
              <li key={at}>{step}</li>
            ))}
          </ol>
        </>
      )}
      {made.rows !== null && (
        <p>
          Of {made.rows.given} rows given, it added {made.rows.added}, changed {made.rows.changed}, left{' '}
          {made.rows.unchanged} as they were, and removed {made.rows.removed}.
        </p>
      )}
      {made.warnings.length > 0 && (
        <div className="note warning" role="note">
          <p>
            <strong>This change cost more than was asked for.</strong>
          </p>
          <ul>
            {made.warnings.map((warning) => (
              <li key={warning}>{warning}</li>
            ))}
          </ul>
        </div>
      )}
      <p className="agent-proposal-state automatic">
        The agent made this change under your name, without asking, because the chat was in auto mode.
      </p>
    </div>
  )
}
