import { useQuery } from '@tanstack/react-query'
import { agentKeys, getAgentAvailability, type AgentAvailability } from '../../api/agent'

const notAvailable: AgentAvailability = { isAvailable: false, provider: null, default: null, models: [], allowsAuto: false }

/**
 * Whether the deployment's agent can be chatted with right now. It is asked again every now
 * and then, since an administrator can offer the agent or stop offering it at any time, and
 * until the answer is there the agent is not available: nothing of it is shown.
 */
export function useAgentAvailability(): AgentAvailability {
  const availability = useQuery({
    queryKey: agentKeys.availability,
    queryFn: getAgentAvailability,
    staleTime: 30_000,
    refetchInterval: 60_000,
  })
  return availability.data ?? notAvailable
}
