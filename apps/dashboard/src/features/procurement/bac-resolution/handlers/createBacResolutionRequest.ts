import type {
  APIResponse,
  MutationBlueprintFromTemplate,
} from 'erpez-shared-lib'
import type { BacResolution } from '../types'
import api from '@/services/api'

export type WhereasClauses = {
  whereasClauseId: string
  order: number
}

export type CreateBacResolutionPayload = {
  sourceType?: 'APPItem' | 'ConsolidatedPR' | string
  appId?: string
  appIds?: string[]
  appItemId?: string
  appItemIds?: string[]
  consolidatedPRId?: string
  title?: string
  abc?: number
  resolutionType?: string
  resolutionNumber?: string
  dateResolved?: string
  resolvedLocation?: string
  whereasClauses?: WhereasClauses[]
  whereasClauseLinks?: { resolutionClauseId: string; order: number }[]
  nowThereforeClauses?: { resolutionClauseId: string; order: number }[]
  resolvedClauses?: { resolutionClauseId: string; order: number }[]
  endUserRepresentativeId?: string
  techRepresentativeId?: string
  bacCommitteeId?: string | null
}

const endpoint = '/bac/projects'

export const createBacResolutionRequest: MutationBlueprintFromTemplate<
  typeof endpoint,
  APIResponse<BacResolution>,
  undefined,
  CreateBacResolutionPayload
> = {
  endpoint,
  fetcher: async ({ finalUrl, payload }) => {
    const response = await api.post<APIResponse<BacResolution>>(
      finalUrl,
      payload,
    )
    return response.data
  },
}
