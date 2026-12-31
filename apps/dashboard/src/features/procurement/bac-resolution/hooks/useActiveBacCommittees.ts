import { useMemo } from 'react'
import { useQuery } from '@tanstack/react-query'
import { bacTwgApi } from '@/features/procurement/bac-twg-management/api'
import type { BACCommitteeDto } from '@/features/procurement/bac-twg-management/types'

export function isHttpForbiddenError(error: unknown): boolean {
  if (!error || typeof error !== 'object') return false
  const maybeAxios = error as { response?: { status?: number }; status?: number }
  return maybeAxios.response?.status === 403 || maybeAxios.status === 403
}

export function extractApiErrorMessage(error: unknown, fallback: string): string {
  if (!error) return fallback
  if (typeof error === 'object') {
    const maybeAxios = error as {
      response?: { data?: { message?: string; title?: string; errors?: string[] } }
      message?: string
    }
    const serverMsg =
      maybeAxios.response?.data?.message ||
      maybeAxios.response?.data?.errors?.[0] ||
      maybeAxios.response?.data?.title
    if (serverMsg) return serverMsg
    if (maybeAxios.message) return maybeAxios.message
  }
  return error instanceof Error ? error.message : fallback
}

export function isBacCommitteeEditableStatus(
  status?: string | null,
  signatoriesLockedAtUtc?: string | null,
): boolean {
  if (signatoriesLockedAtUtc) return false
  const normalized = (status || 'draft').toLowerCase()
  return normalized === 'draft' || normalized === 'returned'
}

export function canApproveBacResolution(resolution?: {
  id?: string | null
  status?: string | null
  signatoriesLockedAtUtc?: string | null
} | null): boolean {
  if (!resolution?.id || resolution.signatoriesLockedAtUtc) return false
  const normalized = (resolution.status || '').toLowerCase()
  return normalized === 'submitted' || normalized === 'for-approval'
}

export function normalizeSignatorySourceMode(
  mode?: string | number | null,
): 'Snapshot' | 'Appointments' | 'LegacyFallback' {
  if (mode === 0 || mode === 'Snapshot') return 'Snapshot'
  if (mode === 1 || mode === 'Appointments') return 'Appointments'
  if (mode === 2 || mode === 'LegacyFallback') return 'LegacyFallback'
  return 'Appointments'
}

export function useActiveBacCommittees(enabled = true) {
  const query = useQuery<BACCommitteeDto[]>({
    queryKey: ['bac-twg', 'committees', true, 'bac-only'],
    queryFn: () => bacTwgApi.getCommittees(true),
    enabled,
    staleTime: 60_000,
    retry: (failureCount, error) => !isHttpForbiddenError(error) && failureCount < 1,
  })

  const committees = useMemo(
    () =>
      (query.data ?? []).filter(
        (c) => c.isActive && c.committeeType === 'BAC',
      ),
    [query.data],
  )

  const isPermissionDenied = isHttpForbiddenError(query.error)
  const isSingleCommittee = !query.isLoading && !query.isError && committees.length === 1
  const isMultiCommittee = !query.isLoading && !query.isError && committees.length > 1
  const autoSelectedCommitteeId = isSingleCommittee ? committees[0].id : undefined

  return {
    committees,
    isLoading: query.isLoading,
    isError: query.isError,
    error: query.error,
    isPermissionDenied,
    isSingleCommittee,
    isMultiCommittee,
    autoSelectedCommitteeId,
    refetch: query.refetch,
  }
}
