import { useMemo, useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import {
  CheckCircle2,
  Download,
  FileText,
  FolderPlus,
  History,
  Info,
  Link2,
  RefreshCw,
  Trash2,
  Unlink,
  XCircle,
} from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/badge'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog'
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table'
import { bacTwgApi } from '../api'
import {
  BAC_APPOINTMENT_ROLE_LABELS,
  BAC_APPOINTMENT_SCOPE_LABELS,
  extractBacApiError,
  isAppointmentClosed,
  type BACAppointmentDto,
  type BACAppointmentStatus,
  type BACProjectAssignmentDto,
  type ErpUserOption,
  type ProcurementProjectOption,
} from '../types'

const STATUS_BADGE_CLASS: Record<BACAppointmentStatus, string> = {
  Draft: 'bg-slate-100 text-slate-700 border-slate-300',
  Active: 'bg-emerald-100 text-emerald-800 border-emerald-300',
  Expired: 'bg-amber-100 text-amber-800 border-amber-300',
  Replaced: 'bg-blue-100 text-blue-800 border-blue-300',
  Revoked: 'bg-red-100 text-red-800 border-red-300',
}

interface AppointmentDetailDialogProps {
  appointmentId: string | null
  tab: 'overview' | 'history' | 'assignments'
  onTabChange: (tab: 'overview' | 'history' | 'assignments') => void
  onClose: () => void
  canManage: boolean
  projects: ProcurementProjectOption[]
  erpUsers: ErpUserOption[]
  onOpenLinkUser: (appointment: BACAppointmentDto) => void
  onOpenSupersede: (appointment: BACAppointmentDto) => void
  onOpenRevoke: (appointment: BACAppointmentDto) => void
  onMutated: (appointmentId: string) => void
}

function todayIso(): string {
  return new Date().toISOString().slice(0, 10)
}

export function AppointmentDetailDialog({
  appointmentId,
  tab,
  onTabChange,
  onClose,
  canManage,
  projects,
  erpUsers,
  onOpenLinkUser,
  onOpenSupersede,
  onOpenRevoke,
  onMutated,
}: AppointmentDetailDialogProps) {
  const [detailError, setDetailError] = useState<string | null>(null)
  const [confirmActivateOpen, setConfirmActivateOpen] = useState(false)
  const [confirmUnlinkOpen, setConfirmUnlinkOpen] = useState(false)

  // Project assignment state
  const [assignProjectId, setAssignProjectId] = useState('')
  const [assignFrom, setAssignFrom] = useState(todayIso())
  const [assignTo, setAssignTo] = useState('')
  const [assignRemarks, setAssignRemarks] = useState('')
  const [assignError, setAssignError] = useState<string | null>(null)
  const [removingAssignment, setRemovingAssignment] = useState<BACProjectAssignmentDto | null>(null)

  const { data: detail, isLoading: detailLoading } = useQuery({
    queryKey: ['bac-appointment-detail', appointmentId],
    queryFn: () => bacTwgApi.getAppointmentById(appointmentId!),
    enabled: Boolean(appointmentId),
  })

  const { data: historyChain = [], isLoading: historyLoading } = useQuery({
    queryKey: ['bac-appointment-history', appointmentId],
    queryFn: () => bacTwgApi.getAppointmentHistory(appointmentId!),
    enabled: Boolean(appointmentId) && tab === 'history',
  })

  const projectTitleMap = useMemo(() => {
    const map = new Map<string, string>()
    for (const p of projects) {
      map.set(p.id, p.contractNo ? `${p.contractNo} — ${p.title}` : p.title)
    }
    return map
  }, [projects])

  const userDisplayMap = useMemo(() => {
    const map = new Map<string, string>()
    for (const u of erpUsers) {
      map.set(u.id, `${u.fullName} (${u.username || u.email})`)
    }
    return map
  }, [erpUsers])

  const activateMutation = useMutation({
    mutationFn: (id: string) => bacTwgApi.activateAppointment(id),
    onSuccess: (updated) => {
      setConfirmActivateOpen(false)
      setDetailError(null)
      onMutated(updated.id)
    },
    onError: (err) => {
      setConfirmActivateOpen(false)
      setDetailError(extractBacApiError(err, 'Unable to activate appointment.').message)
    },
  })

  const unlinkUserMutation = useMutation({
    mutationFn: (id: string) => bacTwgApi.unlinkAppointmentUser(id),
    onSuccess: (updated) => {
      setConfirmUnlinkOpen(false)
      setDetailError(null)
      onMutated(updated.id)
    },
    onError: (err) => {
      setConfirmUnlinkOpen(false)
      setDetailError(extractBacApiError(err, 'Unable to unlink ERP user account.').message)
    },
  })

  const assignProjectMutation = useMutation({
    mutationFn: () =>
      bacTwgApi.assignProject(appointmentId!, {
        procurementProjectId: assignProjectId,
        effectiveFrom: assignFrom,
        effectiveTo: assignTo || null,
        remarks: assignRemarks.trim() || null,
      }),
    onSuccess: () => {
      setAssignProjectId('')
      setAssignTo('')
      setAssignRemarks('')
      setAssignError(null)
      if (appointmentId) onMutated(appointmentId)
    },
    onError: (err) => {
      setAssignError(extractBacApiError(err, 'Unable to assign procurement project.').message)
    },
  })

  const removeAssignmentMutation = useMutation({
    mutationFn: (assignmentId: string) =>
      bacTwgApi.removeProjectAssignment(appointmentId!, assignmentId),
    onSuccess: () => {
      setRemovingAssignment(null)
      setAssignError(null)
      if (appointmentId) onMutated(appointmentId)
    },
    onError: (err) => {
      setRemovingAssignment(null)
      setAssignError(extractBacApiError(err, 'Unable to remove project assignment.').message)
    },
  })

  const handleDownloadDocument = async (fileId: string) => {
    setDetailError(null)
    try {
      const { blob, fileName } = await bacTwgApi.downloadSupportingDocument(fileId)
      const objectUrl = URL.createObjectURL(blob)
      try {
        const anchor = document.createElement('a')
        anchor.href = objectUrl
        anchor.download = fileName
        document.body.appendChild(anchor)
        anchor.click()
        anchor.remove()
      } finally {
        URL.revokeObjectURL(objectUrl)
      }
    } catch (err) {
      setDetailError(extractBacApiError(err, 'Unable to download supporting document.').message)
    }
  }

  const handleAssignSubmit = (e: React.FormEvent) => {
    e.preventDefault()
    setAssignError(null)
    if (!assignProjectId) {
      setAssignError('Please select a procurement project.')
      return
    }
    if (assignTo && assignTo < assignFrom) {
      setAssignError('Assignment Effective To date cannot be earlier than Effective From date.')
      return
    }
    assignProjectMutation.mutate()
  }

  const isClosed = detail ? isAppointmentClosed(detail.status) : false

  return (
    <>
      <Dialog
        open={Boolean(appointmentId)}
        onOpenChange={(open) => {
          if (!open) {
            setDetailError(null)
            setAssignError(null)
            onClose()
          }
        }}
      >
        <DialogContent className="p-0 gap-0 overflow-hidden bg-white sm:max-w-3xl">
          <DialogHeader className="p-6 bg-gradient-to-r from-primary/10 to-primary/5 border-b border-default-200">
            <DialogTitle className="text-lg font-extrabold text-default-900 flex flex-wrap items-center gap-2">
              <span>{detail?.officialName || 'Appointment Details'}</span>
              {detail && (
                <Badge
                  variant="outline"
                  className={`text-[10px] font-bold ${STATUS_BADGE_CLASS[detail.status]}`}
                >
                  {detail.status}
                </Badge>
              )}
            </DialogTitle>
            <DialogDescription className="text-xs text-muted-foreground">
              {detail
                ? `${detail.committeeName || 'Committee'} · Order ${detail.appointmentOrderNumber}`
                : 'Loading appointment record...'}
            </DialogDescription>
          </DialogHeader>

          <div className="p-6 max-h-[74vh] overflow-y-auto">
            {detailLoading || !detail ? (
              <div className="py-12 text-center text-xs text-muted-foreground">
                Loading appointment details...
              </div>
            ) : (
              <Tabs
                value={tab}
                onValueChange={(v) => onTabChange(v as 'overview' | 'history' | 'assignments')}
                className="space-y-4"
              >
                <TabsList className="bg-default-100 p-1 rounded-lg border border-default-200 grid w-full grid-cols-3 h-auto gap-1">
                  <TabsTrigger
                    value="overview"
                    className="py-2 h-auto rounded-md text-xs font-semibold data-[state=active]:bg-white data-[state=active]:text-default-900 data-[state=active]:shadow-sm"
                  >
                    Overview &amp; Lifecycle
                  </TabsTrigger>
                  <TabsTrigger
                    value="history"
                    className="gap-1.5 py-2 h-auto rounded-md text-xs font-semibold data-[state=active]:bg-white data-[state=active]:text-default-900 data-[state=active]:shadow-sm"
                  >
                    <History className="h-3.5 w-3.5 text-purple-600" />
                    History
                  </TabsTrigger>
                  <TabsTrigger
                    value="assignments"
                    className="gap-1.5 py-2 h-auto rounded-md text-xs font-semibold data-[state=active]:bg-white data-[state=active]:text-default-900 data-[state=active]:shadow-sm"
                  >
                    <FolderPlus className="h-3.5 w-3.5 text-emerald-600" />
                    Project Assignments ({detail.projectAssignments.length})
                  </TabsTrigger>
                </TabsList>

              <TabsContent value="overview" className="space-y-4 pt-3">
                {detailError && (
                  <div
                    role="alert"
                    className="rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm text-destructive"
                  >
                    {detailError}
                  </div>
                )}

                <dl className="grid gap-3 rounded-md border p-4 text-sm sm:grid-cols-2">
                  <div>
                    <dt className="text-xs text-muted-foreground">Official Name</dt>
                    <dd className="font-medium">{detail.officialName}</dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Position / Office</dt>
                    <dd>
                      {[detail.officialPosition, detail.officeOrUnitName]
                        .filter(Boolean)
                        .join(' · ') || '—'}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Appointed Role</dt>
                    <dd className="font-medium">
                      {detail.customRoleLabel ||
                        BAC_APPOINTMENT_ROLE_LABELS[detail.appointmentRole] ||
                        detail.appointmentRole}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Scope</dt>
                    <dd>{BAC_APPOINTMENT_SCOPE_LABELS[detail.scope]}</dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Order Number &amp; Date</dt>
                    <dd>
                      <span className="font-mono text-xs">{detail.appointmentOrderNumber}</span> (
                      {detail.appointmentDate})
                    </dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Appointing Authority</dt>
                    <dd>{detail.appointingAuthority}</dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Effective Period</dt>
                    <dd>
                      {detail.effectiveFrom} → {detail.effectiveTo || 'Open-ended'}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Linked ERP User</dt>
                    <dd>
                      {detail.userId
                        ? userDisplayMap.get(detail.userId) || detail.userId
                        : 'Not linked'}
                    </dd>
                  </div>
                </dl>

                <div className="flex flex-wrap items-center justify-between gap-2 rounded-md border p-3 text-sm">
                  <div className="flex items-center gap-2">
                    <FileText className="h-4 w-4 text-primary" />
                    <span>
                      Supporting Document:{' '}
                      <strong>{detail.supportingDocumentFileId ? 'Attached' : 'None'}</strong>
                    </span>
                  </div>
                  {detail.supportingDocumentFileId && (
                    <Button
                      variant="outline"
                      size="sm"
                      onClick={() => void handleDownloadDocument(detail.supportingDocumentFileId!)}
                    >
                      <Download className="mr-1.5 h-3.5 w-3.5" />
                      Download Order
                    </Button>
                  )}
                </div>

                {detail.status === 'Replaced' && (
                  <div className="rounded-md border border-blue-200 bg-blue-50/50 p-3 text-sm text-blue-900">
                    <strong>Superseded:</strong>{' '}
                    {detail.supersessionReason || 'Replaced by newer appointment.'}
                  </div>
                )}
                {detail.status === 'Revoked' && (
                  <div className="rounded-md border border-red-200 bg-red-50/50 p-3 text-sm text-red-900">
                    <strong>Revoked</strong>
                    {detail.revocationOrderNumber ? ` (Order ${detail.revocationOrderNumber})` : ''}:{' '}
                    {detail.revocationReason || 'Revoked.'}
                  </div>
                )}

                {canManage && (
                  <div className="flex flex-wrap gap-2 border-t pt-3">
                    {detail.status === 'Draft' && (
                      <Button
                        onClick={() => setConfirmActivateOpen(true)}
                        size="sm"
                        className="gap-1.5"
                      >
                        <CheckCircle2 className="h-4 w-4" />
                        Activate Appointment
                      </Button>
                    )}

                    {!isClosed && (
                      <>
                        <Button
                          variant="outline"
                          size="sm"
                          className="gap-1.5"
                          onClick={() => onOpenLinkUser(detail)}
                        >
                          <Link2 className="h-4 w-4" />
                          {detail.userId ? 'Change ERP User' : 'Link ERP User'}
                        </Button>

                        {detail.userId && (
                          <Button
                            variant="outline"
                            size="sm"
                            className="gap-1.5"
                            onClick={() => setConfirmUnlinkOpen(true)}
                          >
                            <Unlink className="h-4 w-4" />
                            Unlink ERP User
                          </Button>
                        )}
                      </>
                    )}

                    {detail.status !== 'Replaced' && detail.status !== 'Revoked' && (
                      <>
                        <Button
                          variant="outline"
                          size="sm"
                          className="gap-1.5"
                          onClick={() => onOpenSupersede(detail)}
                        >
                          <RefreshCw className="h-4 w-4" />
                          Supersede
                        </Button>
                        <Button
                          variant="destructive"
                          size="sm"
                          className="gap-1.5"
                          onClick={() => onOpenRevoke(detail)}
                        >
                          <XCircle className="h-4 w-4" />
                          Revoke
                        </Button>
                      </>
                    )}
                  </div>
                )}
              </TabsContent>

              <TabsContent value="history" className="space-y-3 pt-3">
                <p className="text-xs text-muted-foreground">
                  Complete supersession chain preserved in chronological order. Historical records
                  are never overwritten or deleted.
                </p>

                {historyLoading ? (
                  <div className="py-6 text-center text-sm text-muted-foreground">
                    Loading appointment history...
                  </div>
                ) : historyChain.length === 0 ? (
                  <div className="py-6 text-center text-sm text-muted-foreground">
                    No history records found.
                  </div>
                ) : (
                  <div className="space-y-2">
                    {historyChain.map((entry) => (
                      <div
                        key={entry.id}
                        className={`rounded-md border p-3 text-sm ${
                          entry.id === detail.id ? 'border-primary bg-primary/5' : 'bg-card'
                        }`}
                      >
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <div className="font-medium">
                            {entry.officialName} —{' '}
                            <span className="font-mono text-xs">{entry.appointmentOrderNumber}</span>
                          </div>
                          <span
                            className={`inline-flex items-center rounded-full border px-2 py-0.5 text-xs font-medium ${STATUS_BADGE_CLASS[entry.status]}`}
                          >
                            {entry.status}
                          </span>
                        </div>
                        <div className="mt-1 text-xs text-muted-foreground">
                          {BAC_APPOINTMENT_ROLE_LABELS[entry.appointmentRole] ??
                            entry.appointmentRole}{' '}
                          · Effective {entry.effectiveFrom} → {entry.effectiveTo || 'Open-ended'}
                        </div>
                        {entry.supersessionReason && (
                          <div className="mt-1 text-xs text-blue-800">
                            Supersession reason: {entry.supersessionReason}
                          </div>
                        )}
                        {entry.revocationReason && (
                          <div className="mt-1 text-xs text-red-800">
                            Revocation reason: {entry.revocationReason}
                          </div>
                        )}
                      </div>
                    ))}
                  </div>
                )}
              </TabsContent>

              <TabsContent value="assignments" className="space-y-4 pt-3">
                <div className="flex items-start gap-2 rounded-md border bg-muted/40 p-3 text-xs text-muted-foreground">
                  <Info className="mt-0.5 h-4 w-4 shrink-0 text-primary" />
                  <span>
                    <strong>Committee Appointment vs. Project Assignment:</strong> A standing
                    committee appointment grants general committee authority, whereas a project
                    assignment binds this appointment to a specific procurement project for explicit
                    project-level verification (required for Project-Specific appointments and TWG
                    assignments).
                  </span>
                </div>

                {assignError && (
                  <div
                    role="alert"
                    className="rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm text-destructive"
                  >
                    {assignError}
                  </div>
                )}

                <div className="rounded-md border">
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>Procurement Project</TableHead>
                        <TableHead>Effective Dates</TableHead>
                        <TableHead>Status</TableHead>
                        <TableHead>Remarks</TableHead>
                        <TableHead className="text-right">Action</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {detail.projectAssignments.length === 0 ? (
                        <TableRow>
                          <TableCell
                            colSpan={5}
                            className="py-6 text-center text-sm text-muted-foreground"
                          >
                            No procurement projects assigned to this appointment.
                          </TableCell>
                        </TableRow>
                      ) : (
                        detail.projectAssignments.map((pa) => (
                          <TableRow key={pa.id}>
                            <TableCell className="font-medium">
                              {projectTitleMap.get(pa.procurementProjectId) ||
                                pa.procurementProjectId}
                            </TableCell>
                            <TableCell className="text-xs">
                              {pa.effectiveFrom} → {pa.effectiveTo || 'Open-ended'}
                            </TableCell>
                            <TableCell>
                              <Badge variant={pa.isActive ? 'default' : 'secondary'}>
                                {pa.isActive ? 'Active' : 'Inactive'}
                              </Badge>
                            </TableCell>
                            <TableCell className="text-xs text-muted-foreground">
                              {pa.remarks || '—'}
                            </TableCell>
                            <TableCell className="text-right">
                              {canManage && (
                                <Button
                                  variant="ghost"
                                  size="sm"
                                  className="text-destructive"
                                  onClick={() => setRemovingAssignment(pa)}
                                  aria-label={`Remove assignment ${pa.id}`}
                                >
                                  <Trash2 className="h-4 w-4" />
                                </Button>
                              )}
                            </TableCell>
                          </TableRow>
                        ))
                      )}
                    </TableBody>
                  </Table>
                </div>

                {canManage && !isClosed && (
                  <form onSubmit={handleAssignSubmit} className="space-y-3 rounded-md border p-3">
                    <div className="text-sm font-medium">Assign to Procurement Project</div>
                    <div className="grid gap-3 sm:grid-cols-3">
                      <div className="space-y-1">
                        <Label htmlFor="assign-project">Project *</Label>
                        <select
                          id="assign-project"
                          value={assignProjectId}
                          onChange={(e) => setAssignProjectId(e.target.value)}
                          className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
                        >
                          <option value="">Select project...</option>
                          {projects.map((p) => (
                            <option key={p.id} value={p.id}>
                              {p.contractNo ? `${p.contractNo} — ${p.title}` : p.title}
                            </option>
                          ))}
                        </select>
                      </div>
                      <div className="space-y-1">
                        <Label htmlFor="assign-from">Effective From *</Label>
                        <Input
                          id="assign-from"
                          type="date"
                          value={assignFrom}
                          onChange={(e) => setAssignFrom(e.target.value)}
                          required
                        />
                      </div>
                      <div className="space-y-1">
                        <Label htmlFor="assign-to">Effective To</Label>
                        <Input
                          id="assign-to"
                          type="date"
                          value={assignTo}
                          onChange={(e) => setAssignTo(e.target.value)}
                        />
                      </div>
                    </div>
                    <div className="space-y-1">
                      <Label htmlFor="assign-remarks">Remarks</Label>
                      <Input
                        id="assign-remarks"
                        value={assignRemarks}
                        onChange={(e) => setAssignRemarks(e.target.value)}
                        placeholder="Optional assignment remarks"
                        maxLength={1000}
                      />
                    </div>
                    <Button type="submit" size="sm" disabled={assignProjectMutation.isPending}>
                      {assignProjectMutation.isPending ? 'Assigning...' : 'Add Project Assignment'}
                    </Button>
                  </form>
                )}
              </TabsContent>
            </Tabs>
          )}
          </div>

          <div className="p-4 bg-default-50 border-t border-default-200 flex items-center justify-end">
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => {
                setDetailError(null)
                setAssignError(null)
                onClose()
              }}
            >
              Close
            </Button>
          </div>
        </DialogContent>
      </Dialog>

      <AlertDialog open={confirmActivateOpen} onOpenChange={setConfirmActivateOpen}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Activate Official Appointment?</AlertDialogTitle>
            <AlertDialogDescription>
              This will transition the appointment from <strong>Draft</strong> to{' '}
              <strong>Active</strong> so it can be verified within its effective dates.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => appointmentId && activateMutation.mutate(appointmentId)}
              disabled={activateMutation.isPending}
            >
              Confirm Activation
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog open={confirmUnlinkOpen} onOpenChange={setConfirmUnlinkOpen}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Unlink ERP User Account?</AlertDialogTitle>
            <AlertDialogDescription>
              Unlinking removes the ERP account association while preserving the official appointee
              identity and full appointment history.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => appointmentId && unlinkUserMutation.mutate(appointmentId)}
              disabled={unlinkUserMutation.isPending}
            >
              Unlink Account
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog
        open={Boolean(removingAssignment)}
        onOpenChange={(open) => {
          if (!open) setRemovingAssignment(null)
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Remove Project Assignment?</AlertDialogTitle>
            <AlertDialogDescription>
              This soft-deletes the project assignment so it no longer applies to project-level
              appointment verification.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              onClick={() =>
                removingAssignment && removeAssignmentMutation.mutate(removingAssignment.id)
              }
              disabled={removeAssignmentMutation.isPending}
            >
              Remove Assignment
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </>
  )
}
