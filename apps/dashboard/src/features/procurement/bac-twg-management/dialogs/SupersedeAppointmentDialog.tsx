import { useEffect, useRef, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { Upload } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { Switch } from '@/components/ui/switch'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import { bacTwgApi } from '../api'
import {
  BAC_APPOINTMENT_ROLE_LABELS,
  extractBacApiError,
  type BACAppointmentDto,
  type BACAppointmentRole,
  type BACAppointmentScope,
} from '../types'

interface SupersedeAppointmentDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  priorAppointment: BACAppointmentDto | null
  onSuperseded: (replacement: BACAppointmentDto) => void
}

interface SupersedeFormState {
  officialName: string
  officialPosition: string
  officeOrUnitName: string
  appointmentRole: BACAppointmentRole
  customRoleLabel: string
  scope: BACAppointmentScope
  appointmentOrderNumber: string
  appointmentDate: string
  appointingAuthority: string
  effectiveFrom: string
  effectiveTo: string
  userId: string
  supportingDocumentFileId: string
  supportingDocumentName: string
  reason: string
  activateImmediately: boolean
}

function todayIso(): string {
  return new Date().toISOString().slice(0, 10)
}

function buildInitialState(prior: BACAppointmentDto | null): SupersedeFormState {
  const today = todayIso()
  return {
    officialName: prior?.officialName ?? '',
    officialPosition: prior?.officialPosition ?? '',
    officeOrUnitName: prior?.officeOrUnitName ?? '',
    appointmentRole: prior?.appointmentRole ?? 'RegularMember',
    customRoleLabel: prior?.customRoleLabel ?? '',
    scope: prior?.scope ?? 'CommitteeStanding',
    appointmentOrderNumber: '',
    appointmentDate: today,
    appointingAuthority: prior?.appointingAuthority ?? '',
    effectiveFrom: today,
    effectiveTo: '',
    userId: prior?.userId ?? '',
    supportingDocumentFileId: '',
    supportingDocumentName: '',
    reason: '',
    activateImmediately: false,
  }
}

export function SupersedeAppointmentDialog({
  open,
  onOpenChange,
  priorAppointment,
  onSuperseded,
}: SupersedeAppointmentDialogProps) {
  const [form, setForm] = useState<SupersedeFormState>(() => buildInitialState(priorAppointment))
  const [formError, setFormError] = useState<string | null>(null)
  const [uploading, setUploading] = useState(false)

  const submittedFileIdRef = useRef<string | null>(null)
  const cleanedFileIdsRef = useRef<Set<string>>(new Set())

  useEffect(() => {
    if (open && priorAppointment) {
      submittedFileIdRef.current = null
      setForm(buildInitialState(priorAppointment))
      setFormError(null)
    }
  }, [open, priorAppointment])

  const cleanupTempFileBestEffort = (fileId: string) => {
    if (!fileId) return
    if (submittedFileIdRef.current === fileId) return
    if (cleanedFileIdsRef.current.has(fileId)) return
    cleanedFileIdsRef.current.add(fileId)
    void bacTwgApi.deleteTempSupportingDocument(fileId).catch(() => {
      // Best-effort cleanup must never block dialog closing or mask user errors.
    })
  }

  const handleDialogOpenChange = (nextOpen: boolean) => {
    if (!nextOpen) {
      if (form.supportingDocumentFileId) {
        cleanupTempFileBestEffort(form.supportingDocumentFileId)
      }
      setFormError(null)
    }
    onOpenChange(nextOpen)
  }

  const handleFileUpload = async (file: File) => {
    setUploading(true)
    setFormError(null)
    try {
      const fileId = await bacTwgApi.uploadSupportingDocument(file)
      if (form.supportingDocumentFileId) {
        cleanupTempFileBestEffort(form.supportingDocumentFileId)
      }
      setForm((f) => ({
        ...f,
        supportingDocumentFileId: fileId,
        supportingDocumentName: file.name,
      }))
    } catch (err) {
      setFormError(extractBacApiError(err, 'Failed to upload supporting document.').message)
    } finally {
      setUploading(false)
    }
  }

  const supersedeMutation = useMutation({
    mutationFn: () =>
      bacTwgApi.supersedeAppointment(priorAppointment!.id, {
        officialName: form.officialName.trim(),
        officialPosition: form.officialPosition.trim() || null,
        officeOrUnitName: form.officeOrUnitName.trim() || null,
        appointmentRole: form.appointmentRole,
        customRoleLabel: form.customRoleLabel.trim() || null,
        scope: form.scope,
        appointmentOrderNumber: form.appointmentOrderNumber.trim(),
        appointmentDate: form.appointmentDate,
        appointingAuthority: form.appointingAuthority.trim(),
        effectiveFrom: form.effectiveFrom,
        effectiveTo: form.effectiveTo || null,
        reason: form.reason.trim(),
        supportingDocumentFileId: form.supportingDocumentFileId || null,
        userId: form.userId.trim() || null,
        activateImmediately: form.activateImmediately,
      }),
    onSuccess: (replacement) => {
      if (form.supportingDocumentFileId) {
        submittedFileIdRef.current = form.supportingDocumentFileId
      }
      setFormError(null)
      onOpenChange(false)
      onSuperseded(replacement)
    },
    onError: (err) => {
      setFormError(extractBacApiError(err, 'Unable to supersede appointment.').message)
    },
  })

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault()
    setFormError(null)
    if (!priorAppointment) return
    if (
      !form.officialName.trim() ||
      !form.appointmentOrderNumber.trim() ||
      !form.appointingAuthority.trim() ||
      !form.reason.trim()
    ) {
      setFormError(
        'Official name, new appointment order number, appointing authority, and supersession reason are required.',
      )
      return
    }
    if (form.effectiveTo && form.effectiveTo < form.effectiveFrom) {
      setFormError('Effective To date cannot be earlier than Effective From date.')
      return
    }
    supersedeMutation.mutate()
  }

  return (
    <Dialog open={open} onOpenChange={handleDialogOpenChange}>
      <DialogContent className="p-0 gap-0 overflow-hidden bg-white sm:max-w-2xl">
        <form onSubmit={handleSubmit}>
          <DialogHeader className="p-6 bg-gradient-to-r from-primary/10 to-primary/5 border-b border-default-200">
            <DialogTitle className="text-lg font-extrabold text-default-900">
              Supersede Official Appointment
            </DialogTitle>
            <DialogDescription className="text-xs text-muted-foreground">
              Supersession marks the prior appointment as <strong>Replaced</strong> and creates a
              linked replacement record in the same committee, preserving full history.
            </DialogDescription>
          </DialogHeader>

          <div className="p-6 space-y-4 max-h-[72vh] overflow-y-auto">
            {formError && (
              <div
                role="alert"
                className="rounded-md border border-destructive/40 bg-destructive/5 p-3 text-xs text-destructive"
              >
                {formError}
              </div>
            )}

          <div className="space-y-1.5">
            <Label htmlFor="sup-reason">Supersession Reason *</Label>
            <Textarea
              id="sup-reason"
              value={form.reason}
              onChange={(e) => setForm((f) => ({ ...f, reason: e.target.value }))}
              placeholder="e.g., Annual BAC reconstitution order"
              rows={2}
              maxLength={1000}
              required
            />
          </div>

          <div className="grid gap-4 sm:grid-cols-2">
            <div className="space-y-1.5">
              <Label htmlFor="sup-name">New Official Name *</Label>
              <Input
                id="sup-name"
                value={form.officialName}
                onChange={(e) => setForm((f) => ({ ...f, officialName: e.target.value }))}
                required
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="sup-order">New Appointment Order Number *</Label>
              <Input
                id="sup-order"
                value={form.appointmentOrderNumber}
                onChange={(e) =>
                  setForm((f) => ({ ...f, appointmentOrderNumber: e.target.value }))
                }
                placeholder="e.g., SO-2026-011"
                required
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="sup-role">Appointment Role *</Label>
              <select
                id="sup-role"
                value={form.appointmentRole}
                onChange={(e) =>
                  setForm((f) => ({
                    ...f,
                    appointmentRole: e.target.value as BACAppointmentRole,
                  }))
                }
                className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
              >
                {(Object.keys(BAC_APPOINTMENT_ROLE_LABELS) as BACAppointmentRole[]).map((key) => (
                  <option key={key} value={key}>
                    {BAC_APPOINTMENT_ROLE_LABELS[key]}
                  </option>
                ))}
              </select>
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="sup-authority">Appointing Authority *</Label>
              <Input
                id="sup-authority"
                value={form.appointingAuthority}
                onChange={(e) => setForm((f) => ({ ...f, appointingAuthority: e.target.value }))}
                required
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="sup-from">Effective From *</Label>
              <Input
                id="sup-from"
                type="date"
                value={form.effectiveFrom}
                onChange={(e) => setForm((f) => ({ ...f, effectiveFrom: e.target.value }))}
                required
              />
            </div>
            <div className="space-y-1.5">
              <Label htmlFor="sup-to">Effective To</Label>
              <Input
                id="sup-to"
                type="date"
                value={form.effectiveTo}
                onChange={(e) => setForm((f) => ({ ...f, effectiveTo: e.target.value }))}
              />
            </div>
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="sup-doc">Replacement Supporting Document (Optional)</Label>
            {form.supportingDocumentFileId ? (
              <div className="flex items-center justify-between rounded-md border bg-muted/30 px-3 py-2 text-sm">
                <div className="flex items-center gap-2">
                  <Upload className="h-4 w-4 text-primary" />
                  <span>{form.supportingDocumentName || form.supportingDocumentFileId}</span>
                </div>
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  onClick={() => {
                    cleanupTempFileBestEffort(form.supportingDocumentFileId)
                    setForm((f) => ({
                      ...f,
                      supportingDocumentFileId: '',
                      supportingDocumentName: '',
                    }))
                  }}
                >
                  Remove
                </Button>
              </div>
            ) : (
              <Input
                id="sup-doc"
                type="file"
                accept=".pdf,.png,.jpg,.jpeg"
                disabled={uploading}
                onChange={(e) => {
                  const file = e.target.files?.[0]
                  if (file) void handleFileUpload(file)
                }}
              />
            )}
          </div>

          <div className="flex items-center justify-between rounded-lg border border-default-200 bg-default-50/60 p-3">
            <div>
              <Label htmlFor="sup-activate" className="text-xs font-semibold">
                Activate Replacement Immediately
              </Label>
              <p className="text-[11px] text-muted-foreground mt-0.5">
                Leave unchecked to create the replacement in Draft status.
              </p>
            </div>
            <Switch
              id="sup-activate"
              checked={form.activateImmediately}
              onCheckedChange={(checked) =>
                setForm((f) => ({ ...f, activateImmediately: checked }))
              }
            />
          </div>
          </div>

          <DialogFooter className="p-4 bg-default-50 border-t border-default-200 flex items-center justify-end gap-2">
            <Button
              type="button"
              variant="outline"
              onClick={() => handleDialogOpenChange(false)}
              disabled={supersedeMutation.isPending}
            >
              Cancel
            </Button>
            <Button
              type="submit"
              color="primary"
              className="font-semibold"
              disabled={supersedeMutation.isPending || uploading}
            >
              {supersedeMutation.isPending ? 'Superseding...' : 'Confirm Supersession'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
