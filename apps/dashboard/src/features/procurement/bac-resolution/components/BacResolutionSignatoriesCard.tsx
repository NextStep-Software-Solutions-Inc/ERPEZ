import {
  AlertTriangle,
  Building2,
  CheckCircle2,
  Info,
  Loader2,
  Lock,
  RefreshCw,
  ShieldAlert,
  ShieldCheck,
  Users,
} from 'lucide-react'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { useBacResolutionSignatoriesPreview } from '../handlers/hooks'
import {
  extractApiErrorMessage,
  isHttpForbiddenError,
  normalizeSignatorySourceMode,
} from '../hooks/useActiveBacCommittees'
import type { ResolvedBacResolutionSignatories } from '../types'

export interface BacResolutionSignatoriesCardProps {
  resolutionId?: string | null
  resolutionNumber?: string | null
  /** Optional pre-fetched preview data (used in approval dialog or unit tests). */
  previewOverride?: ResolvedBacResolutionSignatories | null
  compact?: boolean
}

export function BacResolutionSignatoriesCard({
  resolutionId,
  resolutionNumber,
  previewOverride,
  compact = false,
}: BacResolutionSignatoriesCardProps) {
  const shouldFetch = Boolean(resolutionId) && previewOverride === undefined

  const {
    data: responseData,
    isPending,
    isError,
    error,
    refetch,
  } = useBacResolutionSignatoriesPreview({
    pathParams: { resolutionId: resolutionId || '' },
    queryParams: {},
    enabled: shouldFetch,
  })

  const preview = previewOverride !== undefined ? previewOverride : responseData?.data

  if (!resolutionId && !preview) {
    return (
      <Card className="border border-default-200 shadow-sm">
        <CardHeader className="pb-3">
          <CardTitle className="text-sm font-semibold flex items-center gap-2">
            <Users className="h-4 w-4 text-primary" />
            Bids and Awards Committee Signatories
          </CardTitle>
        </CardHeader>
        <CardContent className="text-xs text-muted-foreground">
          No BAC Resolution record is linked to this project yet.
        </CardContent>
      </Card>
    )
  }

  if (shouldFetch && isPending) {
    return (
      <Card className="border border-default-200 shadow-sm">
        <CardHeader className="pb-3">
          <CardTitle className="text-sm font-semibold flex items-center gap-2">
            <Users className="h-4 w-4 text-primary" />
            Bids and Awards Committee Signatories
          </CardTitle>
        </CardHeader>
        <CardContent>
          <div
            className="flex items-center gap-2 py-4 text-xs text-muted-foreground"
            role="status"
            aria-live="polite"
          >
            <Loader2 className="h-4 w-4 animate-spin text-primary" />
            Resolving appointed BAC signatories...
          </div>
        </CardContent>
      </Card>
    )
  }

  if (shouldFetch && isError) {
    const forbidden = isHttpForbiddenError(error)
    return (
      <Card className="border border-destructive/30 shadow-sm">
        <CardHeader className="pb-3">
          <CardTitle className="text-sm font-semibold flex items-center gap-2 text-destructive">
            {forbidden ? (
              <ShieldAlert className="h-4 w-4" />
            ) : (
              <AlertTriangle className="h-4 w-4" />
            )}
            Bids and Awards Committee Signatories
          </CardTitle>
        </CardHeader>
        <CardContent className="space-y-3 text-xs">
          <p className="text-destructive" role="alert">
            {forbidden
              ? 'You do not have permission to view the BAC signatory preview for this resolution.'
              : extractApiErrorMessage(error, 'Failed to load BAC signatory preview.')}
          </p>
          {!forbidden && (
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => void refetch()}
              className="gap-1.5 h-7 text-xs"
            >
              <RefreshCw className="h-3.5 w-3.5" />
              Retry
            </Button>
          )}
        </CardContent>
      </Card>
    )
  }

  if (!preview?.snapshot) {
    return (
      <Card className="border border-default-200 shadow-sm">
        <CardHeader className="pb-3">
          <CardTitle className="text-sm font-semibold flex items-center gap-2">
            <Users className="h-4 w-4 text-primary" />
            Bids and Awards Committee Signatories
          </CardTitle>
        </CardHeader>
        <CardContent className="text-xs text-muted-foreground">
          Signatory preview data is unavailable for this resolution.
        </CardContent>
      </Card>
    )
  }

  const { snapshot, warnings = [], blockingErrors = [], isValidForFinalization } = preview
  const sourceMode = normalizeSignatorySourceMode(snapshot.sourceMode)
  const isLockedSnapshot = sourceMode === 'Snapshot' || Boolean(snapshot.lockedAtUtc)
  const bacMembers = snapshot.bacMembers ?? []

  return (
    <Card className="border border-default-200 shadow-sm">
      <CardHeader className="pb-3">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <CardTitle className="text-sm font-semibold flex items-center gap-2">
            <Users className="h-4 w-4 text-primary" />
            <span>
              Bids and Awards Committee Signatories
              {resolutionNumber ? ` — ${resolutionNumber}` : ''}
            </span>
          </CardTitle>

          <div className="flex flex-wrap items-center gap-1.5">
            {isLockedSnapshot ? (
              <Badge className="gap-1 bg-emerald-600 hover:bg-emerald-600 text-white text-[10px]">
                <Lock className="h-3 w-3" />
                Locked Signatory Snapshot
              </Badge>
            ) : sourceMode === 'LegacyFallback' ? (
              <Badge
                variant="outline"
                className="text-[10px] border-amber-300 bg-amber-50 text-amber-800"
              >
                Legacy BAC Fallback
              </Badge>
            ) : (
              <Badge
                variant="outline"
                className="text-[10px] border-primary/30 bg-primary/5 text-primary"
              >
                Live Appointments Preview
              </Badge>
            )}

            {!isLockedSnapshot && (
              isValidForFinalization ? (
                <Badge
                  variant="outline"
                  className="gap-1 text-[10px] border-emerald-300 bg-emerald-50 text-emerald-700"
                >
                  <CheckCircle2 className="h-3 w-3" />
                  Ready for Approval
                </Badge>
              ) : (
                <Badge
                  variant="outline"
                  className="gap-1 text-[10px] border-destructive/40 bg-destructive/10 text-destructive"
                >
                  <AlertTriangle className="h-3 w-3" />
                  Action Required
                </Badge>
              )
            )}
          </div>
        </div>
      </CardHeader>

      <CardContent className="space-y-4 text-xs">
        {/* Committee & Snapshot Metadata Bar */}
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-default-200 bg-default-50/70 px-3 py-2">
          <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
            <span className="inline-flex items-center gap-1.5 font-medium text-foreground">
              <Building2 className="h-3.5 w-3.5 text-primary" />
              {snapshot.committeeName
                ? `${snapshot.committeeCode ? `${snapshot.committeeCode} — ` : ''}${snapshot.committeeName}`
                : sourceMode === 'LegacyFallback'
                  ? 'Agency BAC (Legacy Directory)'
                  : 'No BAC Committee Selected'}
            </span>
            {snapshot.resolvedAsOfDate && (
              <span className="text-muted-foreground">
                Effective as of <span className="font-medium text-foreground">{snapshot.resolvedAsOfDate}</span>
              </span>
            )}
          </div>

          {isLockedSnapshot && snapshot.lockedAtUtc && (
            <span className="inline-flex items-center gap-1 text-[11px] text-emerald-700 font-medium">
              <ShieldCheck className="h-3.5 w-3.5" />
              Immutable snapshot locked
              {snapshot.lockedBy ? ` by ${snapshot.lockedBy}` : ''} on{' '}
              {new Date(snapshot.lockedAtUtc).toLocaleString('en-US', {
                year: 'numeric',
                month: 'short',
                day: 'numeric',
                hour: '2-digit',
                minute: '2-digit',
              })}
            </span>
          )}
        </div>

        {/* Blocking Validation Errors */}
        {blockingErrors.length > 0 && (
          <div
            role="alert"
            className="rounded-lg border border-destructive/30 bg-destructive/5 p-3 space-y-1.5 text-destructive"
          >
            <div className="flex items-center gap-1.5 font-semibold">
              <AlertTriangle className="h-4 w-4 shrink-0" />
              <span>Signatory Validation Errors ({blockingErrors.length})</span>
            </div>
            <ul className="list-disc pl-5 space-y-1 text-[11px]">
              {blockingErrors.map((msg, idx) => (
                <li key={idx}>{msg}</li>
              ))}
            </ul>
          </div>
        )}

        {/* Non-blocking Warnings */}
        {warnings.length > 0 && (
          <div className="rounded-lg border border-amber-200 bg-amber-50/80 p-3 space-y-1 text-amber-900">
            <div className="flex items-center gap-1.5 font-semibold">
              <Info className="h-4 w-4 shrink-0 text-amber-600" />
              <span>Signatory Notices</span>
            </div>
            <ul className="list-disc pl-5 space-y-0.5 text-[11px]">
              {warnings.map((msg, idx) => (
                <li key={idx}>{msg}</li>
              ))}
            </ul>
          </div>
        )}

        {/* Appointed BAC Members Grid */}
        {bacMembers.length > 0 ? (
          <div className="space-y-2">
            <span className="text-[10px] font-bold uppercase tracking-wider text-muted-foreground block">
              BAC Committee Signatories ({bacMembers.length})
            </span>
            <div
              className={
                compact
                  ? 'grid grid-cols-1 sm:grid-cols-2 gap-2.5'
                  : 'grid grid-cols-1 sm:grid-cols-2 md:grid-cols-3 gap-3'
              }
            >
              {bacMembers.map((member, idx) => (
                <div
                  key={member.appointmentId || `${member.fullName}-${idx}`}
                  className="p-3 rounded-xl bg-default-50 border border-default-200 space-y-0.5"
                >
                  <p className="font-bold text-default-900 text-xs">
                    {member.fullName}
                  </p>
                  <p className="text-primary font-medium text-[11px]">
                    {member.roleLabel}
                  </p>
                  {member.position &&
                    member.position.toLowerCase() !== member.roleLabel.toLowerCase() && (
                      <p className="text-muted-foreground text-[11px]">
                        {member.position}
                      </p>
                    )}
                </div>
              ))}
            </div>
          </div>
        ) : (
          <div className="rounded-lg border border-dashed border-default-300 bg-default-50/50 p-4 text-center text-muted-foreground">
            No appointed BAC signatories resolved for this resolution.
          </div>
        )}

        {/* Provisional Representatives & Head of Procuring Entity */}
        {!compact && (
          <div className="grid grid-cols-1 sm:grid-cols-3 gap-3 pt-2 border-t border-default-100">
            <div className="p-3 rounded-xl bg-white border border-default-200 space-y-0.5">
              <span className="text-[10px] font-semibold uppercase text-muted-foreground block">
                End-User Representative
              </span>
              <p className="font-semibold text-foreground">
                {snapshot.endUserRepName || 'Not assigned'}
              </p>
              {snapshot.endUserRepPosition && (
                <p className="text-[11px] text-muted-foreground">
                  {snapshot.endUserRepPosition}
                </p>
              )}
            </div>

            <div className="p-3 rounded-xl bg-white border border-default-200 space-y-0.5">
              <span className="text-[10px] font-semibold uppercase text-muted-foreground block">
                Technical Representative
              </span>
              <p className="font-semibold text-foreground">
                {snapshot.techRepName || 'Not assigned'}
              </p>
              {snapshot.techRepPosition && (
                <p className="text-[11px] text-muted-foreground">
                  {snapshot.techRepPosition}
                </p>
              )}
            </div>

            <div className="p-3 rounded-xl bg-white border border-default-200 space-y-0.5">
              <span className="text-[10px] font-semibold uppercase text-muted-foreground block">
                Approving Authority (HoPE)
              </span>
              <p className="font-semibold text-foreground">
                {snapshot.headOfAgencyName || 'Head of the Procuring Entity'}
              </p>
              <p className="text-[11px] text-muted-foreground">
                {snapshot.headOfAgencyTitle || 'Head of the Procuring Entity'}
              </p>
            </div>
          </div>
        )}
      </CardContent>
    </Card>
  )
}
