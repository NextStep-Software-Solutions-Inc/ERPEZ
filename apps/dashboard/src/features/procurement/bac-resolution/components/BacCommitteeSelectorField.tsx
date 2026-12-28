import { useEffect } from 'react'
import { AlertTriangle, Building2, Info, Loader2, Lock, ShieldAlert } from 'lucide-react'
import { Label } from '@/components/ui/label'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import {
  extractApiErrorMessage,
  useActiveBacCommittees,
} from '../hooks/useActiveBacCommittees'

export interface BacCommitteeSelectorFieldProps {
  id?: string
  value?: string | null
  onChange: (committeeId: string | undefined) => void
  disabled?: boolean
  lockedReason?: string | null
  error?: string | null
}

export function BacCommitteeSelectorField({
  id = 'bacCommitteeId',
  value,
  onChange,
  disabled = false,
  lockedReason = null,
  error = null,
}: BacCommitteeSelectorFieldProps) {
  const {
    committees,
    isLoading,
    isError,
    error: queryError,
    isPermissionDenied,
    isSingleCommittee,
    isMultiCommittee,
    autoSelectedCommitteeId,
    refetch,
  } = useActiveBacCommittees()

  // Auto-select when exactly one active BAC committee exists and field is editable & unset
  useEffect(() => {
    if (!disabled && !lockedReason && isSingleCommittee && autoSelectedCommitteeId && !value) {
      onChange(autoSelectedCommitteeId)
    }
  }, [disabled, lockedReason, isSingleCommittee, autoSelectedCommitteeId, value, onChange])

  const isLocked = Boolean(lockedReason)
  const isFieldDisabled = disabled || isLocked || isLoading || isPermissionDenied
  const selectedCommittee = committees.find((c) => c.id === value)

  const helperId = `${id}-helper`
  const errorId = `${id}-error`

  return (
    <div className="rounded-lg border border-default-200 bg-white p-4 space-y-3 shadow-xs">
      <div className="flex items-center justify-between gap-2 border-b border-default-200 pb-2">
        <div className="flex items-center gap-2">
          <Building2 className="h-4 w-4 text-primary" />
          <Label htmlFor={id} className="font-bold text-sm text-default-900">
            Responsible BAC Committee
            {isMultiCommittee && !isLocked && (
              <span className="text-destructive ml-1" aria-hidden="true">*</span>
            )}
          </Label>
        </div>

        {isLocked ? (
          <Badge
            variant="outline"
            className="gap-1 text-[10px] border-amber-300 bg-amber-50 text-amber-800"
          >
            <Lock className="h-3 w-3" />
            Locked
          </Badge>
        ) : isSingleCommittee ? (
          <Badge
            variant="outline"
            className="text-[10px] border-emerald-300 bg-emerald-50 text-emerald-700"
          >
            Auto-Selected
          </Badge>
        ) : isMultiCommittee ? (
          <Badge
            variant="outline"
            className="text-[10px] border-primary/30 bg-primary/5 text-primary"
          >
            Selection Required ({committees.length} Active BACs)
          </Badge>
        ) : null}
      </div>

      {isLoading ? (
        <div
          className="flex items-center gap-2 rounded-md border border-default-200 bg-default-50 px-3 py-2.5 text-xs text-muted-foreground"
          role="status"
          aria-live="polite"
        >
          <Loader2 className="h-3.5 w-3.5 animate-spin text-primary" />
          Loading active BAC committees...
        </div>
      ) : isPermissionDenied ? (
        <div
          className="flex items-start gap-2 rounded-md border border-destructive/30 bg-destructive/5 px-3 py-2.5 text-xs text-destructive"
          role="alert"
        >
          <ShieldAlert className="h-4 w-4 shrink-0 mt-0.5" />
          <div>
            <p className="font-semibold">Permission required to view BAC committees</p>
            <p className="text-[11px] opacity-90 mt-0.5">
              You do not have permission to list active BAC committees. Contact your administrator if committee assignment is required.
            </p>
          </div>
        </div>
      ) : isError ? (
        <div
          className="flex items-center justify-between gap-2 rounded-md border border-destructive/30 bg-destructive/5 px-3 py-2.5 text-xs text-destructive"
          role="alert"
        >
          <div className="flex items-start gap-2">
            <AlertTriangle className="h-4 w-4 shrink-0 mt-0.5" />
            <span>
              {extractApiErrorMessage(queryError, 'Failed to load active BAC committees.')}
            </span>
          </div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => void refetch()}
            className="h-7 text-xs shrink-0"
          >
            Retry
          </Button>
        </div>
      ) : committees.length === 0 ? (
        <div
          id={helperId}
          className="flex items-start gap-2 rounded-md border border-default-200 bg-default-50 px-3 py-2.5 text-xs text-muted-foreground"
        >
          <Info className="h-4 w-4 shrink-0 mt-0.5 text-primary" />
          <div>
            <p className="font-medium text-foreground">
              No active BAC committees configured
            </p>
            <p className="text-[11px] mt-0.5">
              Legacy BAC member signatories will be used automatically until committees and official appointments are configured in BAC &amp; TWG Management.
            </p>
          </div>
        </div>
      ) : (
        <div className="space-y-2">
          <select
            id={id}
            name={id}
            value={value ?? ''}
            onChange={(e) => onChange(e.target.value || undefined)}
            disabled={isFieldDisabled}
            aria-required={isMultiCommittee && !isLocked}
            aria-invalid={Boolean(error)}
            aria-describedby={error ? errorId : helperId}
            className="h-10 w-full rounded-md border border-default-300 bg-white px-3 py-2 text-sm text-foreground focus:border-primary focus:outline-none disabled:cursor-not-allowed disabled:bg-default-100 disabled:text-muted-foreground"
          >
            {isMultiCommittee && (
              <option value="">Select responsible BAC committee...</option>
            )}
            {committees.map((committee) => (
              <option key={committee.id} value={committee.id}>
                {committee.code ? `${committee.code} — ${committee.name}` : committee.name}
                {committee.customClassification ? ` (${committee.customClassification})` : ''}
              </option>
            ))}
            {value && !selectedCommittee && (
              <option value={value}>Assigned Committee ({value})</option>
            )}
          </select>

          {lockedReason ? (
            <p id={helperId} className="text-xs text-amber-800 flex items-center gap-1.5">
              <Lock className="h-3.5 w-3.5 shrink-0" />
              {lockedReason}
            </p>
          ) : isSingleCommittee ? (
            <p id={helperId} className="text-xs text-muted-foreground">
              Automatically assigned to the agency&apos;s sole active BAC committee.
            </p>
          ) : (
            <p id={helperId} className="text-xs text-muted-foreground">
              Explicitly select the BAC committee responsible for signing this resolution. Editable only in Draft or Returned status.
            </p>
          )}

          {error && (
            <p id={errorId} role="alert" className="text-xs font-medium text-destructive flex items-center gap-1.5">
              <AlertTriangle className="h-3.5 w-3.5 shrink-0" />
              {error}
            </p>
          )}
        </div>
      )}
    </div>
  )
}
