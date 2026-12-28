import type {
  APIResponse,
  QueryBlueprintFromTemplate,
  QueryKey,
  QueryParams,
} from 'erpez-shared-lib'
import type { ResolvedBacResolutionSignatories } from '../types'
import { api } from '@/services/api'

const endpoint = '/api/bac/resolutions/:resolutionId/signatories-preview'

export const getBacResolutionSignatoriesPreviewRequest: QueryBlueprintFromTemplate<
  typeof endpoint,
  APIResponse<ResolvedBacResolutionSignatories>,
  QueryParams,
  QueryKey
> = {
  endpoint,
  key: ({ url }) => [url],
  fetcher: async ({ finalUrl, signal }) => {
    const response = await api.get<APIResponse<ResolvedBacResolutionSignatories>>(
      finalUrl,
      { signal },
    )
    return response.data
  },
}
