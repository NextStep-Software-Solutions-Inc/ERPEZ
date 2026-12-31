import { useEffect, useRef, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { FileText } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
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
  BAC_APPOINTMENT_SCOPE_LABELS,
  extractBacApiError,
  type BACAppointmentDto,
  type BACAppointmentRole,
  type BACAppointmentScope,
  type BACCommitteeDto,
  type ErpUserOption,
} from '../types'

interface CreateAppointmentDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  activeCommittees: BACCommitteeDto[]
  defaultCommitteeId?: string
  erpUsers: ErpUserOption[]
  userDirectoryUnavailable: boolean
  onCreated: (created: BACAppointmentDto) => void
}

interface CreateFormState {
  bacCommitteeId: string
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
}

function todayIso(): string {
  return new Date().toISOString().slice(0, 10)
}

function buildInitialForm(defaultCommitteeId = ''): CreateFormState {
  const today = todayIso()
  return {
    bacCommitteeId: defaultCommitteeId,
    officialName: '',
    officialPosition: '',
    officeOrUnitName: '',
    appointmentRole: 'RegularMember',
    customRoleLabel: '',
    scope: 'CommitteeStanding',
    appointmentOrderNumber: '',
    appointmentDate: today,
    appointingAuthority: '',
    effectiveFrom: today,
    effectiveTo: '',
    userId: '',
    supportingDocumentFileId: '',
    supportingDocumentName: '',
  }
}

export function CreateAppointmentDialog({
  open,
  onOpenChange,
  activeCommittees,
  defaultCommitteeId = '',
  erpUsers,
  userDirectoryUnavailable,
  onCreated,
}: CreateAppointmentDialogProps) {
  const [form, setForm] = useState<CreateFormState>(() =>
    buildInitialForm(defaultCommitteeId || activeCommittees[0]?.id || ''),
  )
  const [formError, setFormError] = useState<string | null>(null)
  const [uploading, setUploading] = useState(false)

  // Track submitted & already-cleaned temp file IDs to prevent deleting promoted files or double-deleting.
  const submittedFileIdRef = useRef<string | null>(null)
  const cleanedFileIdsRef = useRef<Set<string>>(new Set())

  useEffect(() => {
    if (open) {
      submittedFileIdRef.current = null
      setForm(buildInitialForm(defaultCommitteeId || activeCommittees[0]?.id || ''))
      setFormError(null)
    }
  }, [open, defaultCommitteeId, activeCommittees])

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

  const createMutation = useMutation({
    mutationFn: () =>
      bacTwgApi.createAppointment({
        bacCommitteeId: form.bacCommitteeId,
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
        supportingDocumentFileId: form.supportingDocumentFileId || null,
        userId: form.userId.trim() || null,
      }),
    onSuccess: (created) => {
      if (form.supportingDocumentFileId) {
        submittedFileIdRef.current = form.supportingDocumentFileId
      }
      setFormError(null)
      onOpenChange(false)
      onCreated(created)
    },
    onError: (err) => {
      setFormError(extractBacApiError(err, 'Unable to create appointment.').message)
    },
  })

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault()
    setFormError(null)
    if (!form.bacCommitteeId) {
      setFormError('Please select an active committee.')
      return
    }
    if (
      !form.officialName.trim() ||
      !form.appointmentOrderNumber.trim() ||
      !form.appointingAuthority.trim()
    ) {
      setFormError('Official name, appointment order number, and appointing authority are required.')
      return
    }
    if (form.effectiveTo && form.effectiveTo < form.effectiveFrom) {
      setFormError('Effective To date cannot be earlier than Effective From date.')
      return
    }
    createMutation.mutate()
  }

  return (
    <Dialog open={open} onOpenChange={handleDialogOpenChange}>
      <DialogContent className="p-0 gap-0 overflow-hidden bg-white sm:max-w-2xl">
        <form onSubmit={handleSubmit}>
          <DialogHeader className="p-6 bg-gradient-to-r from-primary/10 to-primary/5 border-b border-default-200">
            <DialogTitle className="text-lg font-extrabold text-default-900">
              Create Official BAC / TWG Appointment
            </DialogTitle>
            <DialogDescription className="text-xs text-muted-foreground">
              New appointments are saved as <strong>Draft</strong> and must be explicitly activated
              before they take effect. Official identity is preserved independently of ERP account
              linkage.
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

          <div className="grid gap-4 sm:grid-cols-2">
            <div className="space-y-1.5">
              <Label htmlFor="create-committee">Active Committee *</Label>
              <select
                id="create-committee"
                value={form.bacCommitteeId}
                onChange={(e) => setForm((f) => ({ ...f, bacCommitteeId: e.target.value }))}
                required
                className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
              >
                <option value="">Select committee...</option>
                {activeCommittees.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.code} — {c.name}
                  </option>
                ))}
              </select>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="create-official-name">Official Name *</Label>
              <Input
                id="create-official-name"
                value={form.officialName}
                onChange={(e) => setForm((f) => ({ ...f, officialName: e.target.value }))}
                placeholder="e.g., Engr. Maria Clara Santos"
                maxLength={200}
                required
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="create-position">Official Position / Title</Label>
              <Input
                id="create-position"
                value={form.officialPosition}
                onChange={(e) => setForm((f) => ({ ...f, officialPosition: e.target.value }))}
                placeholder="e.g., Chief Administrative Officer"
                maxLength={200}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="create-unit">Office / Unit</Label>
              <Input
                id="create-unit"
                value={form.officeOrUnitName}
                onChange={(e) => setForm((f) => ({ ...f, officeOrUnitName: e.target.value }))}
                placeholder="e.g., Administrative Division"
                maxLength={200}
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="create-role">Appointment Role *</Label>
              <select
                id="create-role"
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
              <Label htmlFor="create-scope">Appointment Scope *</Label>
              <select
                id="create-scope"
                value={form.scope}
                onChange={(e) =>
                  setForm((f) => ({ ...f, scope: e.target.value as BACAppointmentScope }))
                }
                className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
              >
                {(Object.keys(BAC_APPOINTMENT_SCOPE_LABELS) as BACAppointmentScope[]).map(
                  (key) => (
                    <option key={key} value={key}>
                      {BAC_APPOINTMENT_SCOPE_LABELS[key]}
                    </option>
                  ),
                )}
              </select>
            </div>

            {form.appointmentRole === 'OtherAuthorizedRole' && (
              <div className="space-y-1.5 sm:col-span-2">
                <Label htmlFor="create-custom-role">Custom Role Label</Label>
                <Input
                  id="create-custom-role"
                  value={form.customRoleLabel}
                  onChange={(e) => setForm((f) => ({ ...f, customRoleLabel: e.target.value }))}
                  placeholder="Specify agency-authorized role title"
                  maxLength={150}
                />
              </div>
            )}

            <div className="space-y-1.5">
              <Label htmlFor="create-order-no">Appointment Order Number *</Label>
              <Input
                id="create-order-no"
                value={form.appointmentOrderNumber}
                onChange={(e) =>
                  setForm((f) => ({ ...f, appointmentOrderNumber: e.target.value }))
                }
                placeholder="e.g., SO-2026-001"
                maxLength={120}
                required
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="create-authority">Appointing Authority *</Label>
              <Input
                id="create-authority"
                value={form.appointingAuthority}
                onChange={(e) => setForm((f) => ({ ...f, appointingAuthority: e.target.value }))}
                placeholder="e.g., Head of Procuring Entity (HoPE)"
                maxLength={200}
                required
              />
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="create-appt-date">Appointment Date *</Label>
              <Input
                id="create-appt-date"
                type="date"
                value={form.appointmentDate}
                onChange={(e) => setForm((f) => ({ ...f, appointmentDate: e.target.value }))}
                required
              />
            </div>

            <div className="grid grid-cols-2 gap-2">
              <div className="space-y-1.5">
                <Label htmlFor="create-effective-from">Effective From *</Label>
                <Input
                  id="create-effective-from"
                  type="date"
                  value={form.effectiveFrom}
                  onChange={(e) => setForm((f) => ({ ...f, effectiveFrom: e.target.value }))}
                  required
                />
              </div>
              <div className="space-y-1.5">
                <Label htmlFor="create-effective-to">Effective To</Label>
                <Input
                  id="create-effective-to"
                  type="date"
                  value={form.effectiveTo}
                  onChange={(e) => setForm((f) => ({ ...f, effectiveTo: e.target.value }))}
                />
              </div>
            </div>
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="create-user-id">Linked ERP User Account (Optional)</Label>
            {!userDirectoryUnavailable && erpUsers.length > 0 ? (
              <select
                id="create-user-id"
                value={form.userId}
                onChange={(e) => setForm((f) => ({ ...f, userId: e.target.value }))}
                className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
              >
                <option value="">None (unlinked official appointment)</option>
                {erpUsers
                  .filter((u) => u.isActive)
                  .map((u) => (
                    <option key={u.id} value={u.id}>
                      {u.fullName} ({u.username || u.email})
                      {u.officeName ? ` — ${u.officeName}` : ''}
                    </option>
                  ))}
              </select>
            ) : (
              <Input
                id="create-user-id"
                value={form.userId}
                onChange={(e) => setForm((f) => ({ ...f, userId: e.target.value }))}
                placeholder="Optional ERP User GUID (leave blank if unlinked)"
              />
            )}
          </div>

          <div className="space-y-1.5">
            <Label htmlFor="create-doc-upload">Supporting Appointment Order Document (Optional)</Label>
            {form.supportingDocumentFileId ? (
              <div className="flex items-center justify-between rounded-md border bg-muted/30 px-3 py-2 text-sm">
                <div className="flex items-center gap-2">
                  <FileText className="h-4 w-4 text-primary" />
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
              <div className="flex items-center gap-3">
                <Input
                  id="create-doc-upload"
                  type="file"
                  accept=".pdf,.png,.jpg,.jpeg"
                  disabled={uploading}
                  onChange={(e) => {
                    const file = e.target.files?.[0]
                    if (file) void handleFileUpload(file)
                  }}
                />
                {uploading && <span className="text-xs text-muted-foreground">Uploading...</span>}
              </div>
            )}
          </div>
          </div>

          <DialogFooter className="p-4 bg-default-50 border-t border-default-200 flex items-center justify-end gap-2">
            <Button
              type="button"
              variant="outline"
              onClick={() => handleDialogOpenChange(false)}
              disabled={createMutation.isPending}
            >
              Cancel
            </Button>
            <Button
              type="submit"
              color="primary"
              className="font-semibold"
              disabled={createMutation.isPending || uploading}
            >
              {createMutation.isPending ? 'Creating...' : 'Create as Draft'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
