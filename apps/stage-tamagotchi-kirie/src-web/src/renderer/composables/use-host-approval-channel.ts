import type { HostApprovalChannel } from '../libs/host-approvals'

import { useHostApprovalChannel as useHostChannel } from '@proj-airi/stage-host-context'

/** The host approvals of the Kirie host, as this window hears and answers them over Eventa. */
export function useHostApprovalChannel(): HostApprovalChannel {
  return useHostChannel()
}
