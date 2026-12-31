import type {
  APIResponse,
  MutationBlueprintFromTemplate,
} from 'erpez-shared-lib'
import type {
  ApproveSpecificBacResolutionPayload,
  BacResolutionSignatorySnapshot,
} from '../types'
import { api } from '@/services/api'

const endpoint = '/api/bac/resolutions/:resolutionId/approve'

export const approveSpecificBacResolutionRequest: MutationBlueprintFromTemplate<
  typeof endpoint,
  APIResponse<BacResolutionSignatorySnapshot>,
  undefined,
  ApproveSpecificBacResolutionPayload
> = {
  endpoint,
  fetcher: async ({ finalUrl, payload }) => {
    const response = await api.post<APIResponse<BacResolutionSignatorySnapshot>>(
      finalUrl,
      {
        remarks: payload?.remarks ?? null,
      },
    )
    return response.data
  },
}
