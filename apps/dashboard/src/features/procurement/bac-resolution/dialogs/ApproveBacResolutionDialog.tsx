import { useState } from 'react'
import { AlertTriangle, Lock } from 'lucide-react'
import {
  ApproveBacResolutionForm,
  type ApproveBacResolutionFormValues,
} from '../forms/ApproveBacResolutionForm'
import { BacResolutionSignatoriesCard } from '../components/BacResolutionSignatoriesCard'
import { ConfirmAlertDialog } from '@/components/ConfirmAlertDialog'
import { ResponsiveDialogDashtail } from '@/components/ResponsiveDialogDashtail'
import { Button } from '@/components/ui/button'
import type { ResolvedBacResolutionSignatories } from '../types'

interface ApproveBacResolutionDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  bacResolutionId: string
  resolutionNumber?: string | null
  signatoriesPreview?: ResolvedBacResolutionSignatories | null
  isSubmitting?: boolean
  onApprove: (values: ApproveBacResolutionFormValues) => Promise<void> | void
}

export function ApproveBacResolutionDialog({
  open,
  onOpenChange,
  bacResolutionId,
  resolutionNumber,
  signatoriesPreview,
  isSubmitting = false,
  onApprove,
}: ApproveBacResolutionDialogProps) {
  const [isDirty, setIsDirty] = useState(false)
  const [showDiscardWarning, setShowDiscardWarning] = useState(false)
  const [showApproveConfirm, setShowApproveConfirm] = useState(false)
  const [pendingValues, setPendingValues] =
    useState<ApproveBacResolutionFormValues | null>(null)

  const hasBlockingErrors =
    signatoriesPreview != null && !signatoriesPreview.isValidForFinalization

  const handleOpenChange = (nextOpen: boolean) => {
    if (!nextOpen && isDirty) {
      setShowDiscardWarning(true)
      return
    }
    onOpenChange(nextOpen)
  }

  const handleSubmit = (values: ApproveBacResolutionFormValues) => {
    if (hasBlockingErrors) return
    setPendingValues(values)
    setShowApproveConfirm(true)
  }

  const handleConfirmApprove = async () => {
    if (pendingValues) {
      await onApprove(pendingValues)
      setShowApproveConfirm(false)
      setPendingValues(null)
    }
  }

  const formId = 'approve-bac-resolution-form'

  return (
    <>
      <ResponsiveDialogDashtail
        open={open && !showDiscardWarning && !showApproveConfirm}
        onOpenChange={handleOpenChange}
        title={
          resolutionNumber
            ? `Approve BAC Resolution ${resolutionNumber}`
            : 'Approve BAC Resolution'
        }
        description="Review the resolved BAC signatories below. Approval will permanently lock the signatory snapshot for this specific resolution."
        size="xl"
        showCloseButton
        footer={
          <div className="flex justify-end gap-3 w-full">
            <Button
              variant="outline"
              onClick={() => handleOpenChange(false)}
              disabled={isSubmitting}
            >
              Cancel
            </Button>
            <Button
              form={formId}
              type="submit"
              disabled={isSubmitting || hasBlockingErrors}
              className="gap-1.5 bg-emerald-600 hover:bg-emerald-700 text-white"
            >
              <Lock className="h-3.5 w-3.5" />
              {isSubmitting ? 'Approving...' : 'Approve & Lock Signatories'}
            </Button>
          </div>
        }
      >
        <div className="space-y-4">
          {hasBlockingErrors && (
            <div
              role="alert"
              className="rounded-lg border border-destructive/30 bg-destructive/5 p-3 flex items-start gap-2 text-xs text-destructive"
            >
              <AlertTriangle className="h-4 w-4 shrink-0 mt-0.5" />
              <div>
                <p className="font-semibold">
                  Approval is blocked until signatory validation errors are resolved.
                </p>
                <p className="text-[11px] opacity-90 mt-0.5">
                  Return this resolution to Draft/Returned to select a valid BAC committee or ensure active BAC appointments exist.
                </p>
              </div>
            </div>
          )}

          <BacResolutionSignatoriesCard
            resolutionId={bacResolutionId}
            resolutionNumber={resolutionNumber}
            previewOverride={signatoriesPreview}
            compact
          />

          <ApproveBacResolutionForm
            formId={formId}
            bacResolutionId={bacResolutionId}
            isLoading={isSubmitting}
            onSubmit={handleSubmit}
            onDirtyChange={setIsDirty}
          />
        </div>
      </ResponsiveDialogDashtail>

      <ConfirmAlertDialog
        open={showApproveConfirm}
        onOpenChange={setShowApproveConfirm}
        title="Approve & Lock BAC Resolution?"
        description={
          resolutionNumber
            ? `Approving ${resolutionNumber} will permanently lock its BAC signatories into an immutable snapshot. Only this resolution will be approved.`
            : 'Approving this BAC Resolution will permanently lock its BAC signatories into an immutable snapshot.'
        }
        confirmLabel="Approve & Lock"
        cancelLabel="Cancel"
        onConfirm={handleConfirmApprove}
        onCancel={() => {
          setShowApproveConfirm(false)
          setPendingValues(null)
        }}
      />

      <ConfirmAlertDialog
        open={showDiscardWarning}
        onOpenChange={setShowDiscardWarning}
        title="Discard approval remarks?"
        description="You have unsaved approval remarks. Do you want to discard them?"
        confirmLabel="Discard"
        cancelLabel="Keep Editing"
        onConfirm={() => {
          setShowDiscardWarning(false)
          setIsDirty(false)
          onOpenChange(false)
        }}
      />
    </>
  )
}
