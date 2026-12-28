import { useMemo, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Plus, Search, ShieldAlert } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/badge'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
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
  type BACAppointmentDto,
  type BACAppointmentStatus,
} from '../types'
import { CreateAppointmentDialog } from '../dialogs/CreateAppointmentDialog'
import { AppointmentDetailDialog } from '../dialogs/AppointmentDetailDialog'
import { LinkAppointmentUserDialog } from '../dialogs/LinkAppointmentUserDialog'
import { SupersedeAppointmentDialog } from '../dialogs/SupersedeAppointmentDialog'
import { RevokeAppointmentDialog } from '../dialogs/RevokeAppointmentDialog'

interface AppointmentsPanelProps {
  canManage: boolean
  /** Controls whether the ERP user directory lookup (/users) is enabled (requires admin.users.manage). */
  canViewUsers?: boolean
  /** Controlled committee filter lifted to parent page (single source of truth). */
  committeeFilter?: string
  onCommitteeFilterChange?: (committeeId: string) => void
}

const STATUS_BADGE_CLASS: Record<BACAppointmentStatus, string> = {
  Draft: 'bg-slate-100 text-slate-700 border-slate-300',
  Active: 'bg-emerald-100 text-emerald-800 border-emerald-300',
  Expired: 'bg-amber-100 text-amber-800 border-amber-300',
  Replaced: 'bg-blue-100 text-blue-800 border-blue-300',
  Revoked: 'bg-red-100 text-red-800 border-red-300',
}

export function AppointmentsPanel({
  canManage,
  canViewUsers = false,
  committeeFilter: controlledCommitteeFilter,
  onCommitteeFilterChange,
}: AppointmentsPanelProps) {
  const queryClient = useQueryClient()

  // Single source of truth: use parent-controlled filter when provided, else local fallback.
  const [uncontrolledCommitteeFilter, setUncontrolledCommitteeFilter] = useState('')
  const committeeFilter = controlledCommitteeFilter ?? uncontrolledCommitteeFilter
  const setCommitteeFilter = onCommitteeFilterChange ?? setUncontrolledCommitteeFilter

  const [statusFilter, setStatusFilter] = useState<BACAppointmentStatus | ''>('')
  const [asOfDateFilter, setAsOfDateFilter] = useState('')
  const [search, setSearch] = useState('')

  // Dialog orchestration state
  const [createOpen, setCreateOpen] = useState(false)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [detailTab, setDetailTab] = useState<'overview' | 'history' | 'assignments'>('overview')
  const [linkTarget, setLinkTarget] = useState<BACAppointmentDto | null>(null)
  const [supersedeTarget, setSupersedeTarget] = useState<BACAppointmentDto | null>(null)
  const [revokeTarget, setRevokeTarget] = useState<BACAppointmentDto | null>(null)

  const { data: committees = [] } = useQuery({
    queryKey: ['bac-committees', false],
    queryFn: () => bacTwgApi.getCommittees(false),
  })

  const activeCommittees = useMemo(() => committees.filter((c) => c.isActive), [committees])

  const {
    data: appointments = [],
    isLoading,
    error,
    refetch,
  } = useQuery({
    queryKey: ['bac-appointments', committeeFilter, statusFilter, asOfDateFilter],
    queryFn: () =>
      bacTwgApi.getAppointments({
        committeeId: committeeFilter || undefined,
        status: statusFilter || undefined,
        asOfDate: asOfDateFilter || undefined,
      }),
  })

  const { data: projects = [] } = useQuery({
    queryKey: ['bac-procurement-projects-options'],
    queryFn: () => bacTwgApi.getProcurementProjects(),
  })

  // Permission-gated: never call GET /users unless the caller holds admin.users.manage (or SuperAdmin).
  const { data: erpUsersResult } = useQuery({
    queryKey: ['bac-erp-users-options'],
    queryFn: () => bacTwgApi.getErpUsers(),
    enabled: canViewUsers,
  })

  const erpUsers = erpUsersResult?.users ?? []
  const userDirectoryUnavailable = !canViewUsers || (erpUsersResult?.directoryUnavailable ?? false)

  const filteredAppointments = useMemo(() => {
    const q = search.trim().toLowerCase()
    if (!q) return appointments
    return appointments.filter(
      (a) =>
        a.officialName.toLowerCase().includes(q) ||
        a.appointmentOrderNumber.toLowerCase().includes(q) ||
        (a.committeeName || '').toLowerCase().includes(q) ||
        (a.officialPosition || '').toLowerCase().includes(q),
    )
  }, [appointments, search])

  const invalidateAppointmentQueries = (id?: string | null) => {
    queryClient.invalidateQueries({ queryKey: ['bac-appointments'] })
    queryClient.invalidateQueries({ queryKey: ['bac-committees'] })
    if (id) {
      queryClient.invalidateQueries({ queryKey: ['bac-appointment-detail', id] })
      queryClient.invalidateQueries({ queryKey: ['bac-appointment-history', id] })
    }
  }

  const queryError = error ? extractBacApiError(error, 'Failed to load appointments.') : null

  return (
    <div className="space-y-4">
      <div className="flex flex-col gap-3 lg:flex-row lg:items-end lg:justify-between">
        <div className="grid flex-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <div className="relative">
            <Label htmlFor="appt-search" className="sr-only">
              Search appointments
            </Label>
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
            <Input
              id="appt-search"
              placeholder="Search name, order no., committee..."
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              className="pl-9"
            />
          </div>

          <select
            aria-label="Filter by committee"
            value={committeeFilter}
            onChange={(e) => setCommitteeFilter(e.target.value)}
            className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
          >
            <option value="">All committees</option>
            {committees.map((c) => (
              <option key={c.id} value={c.id}>
                {c.code} — {c.name}
              </option>
            ))}
          </select>

          <select
            aria-label="Filter by status"
            value={statusFilter}
            onChange={(e) => setStatusFilter(e.target.value as BACAppointmentStatus | '')}
            className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
          >
            <option value="">All statuses</option>
            <option value="Draft">Draft</option>
            <option value="Active">Active</option>
            <option value="Expired">Expired</option>
            <option value="Replaced">Replaced (Superseded)</option>
            <option value="Revoked">Revoked</option>
          </select>

          <Input
            type="date"
            aria-label="Filter effective as of date"
            value={asOfDateFilter}
            onChange={(e) => setAsOfDateFilter(e.target.value)}
            title="Filter effective appointments as of date"
          />
        </div>

        {canManage && (
          <Button onClick={() => setCreateOpen(true)} className="gap-2 self-start lg:self-auto">
            <Plus className="h-4 w-4" />
            Create Appointment
          </Button>
        )}
      </div>

      {queryError && (
        <div
          role="alert"
          className="flex items-start justify-between gap-3 rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm text-destructive"
        >
          <div className="flex items-start gap-2">
            <ShieldAlert className="mt-0.5 h-4 w-4 shrink-0" />
            <span>{queryError.message}</span>
          </div>
          <Button variant="outline" size="sm" onClick={() => refetch()}>
            Retry
          </Button>
        </div>
      )}

      <div className="rounded-md border bg-card">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Official Appointee</TableHead>
              <TableHead>Committee</TableHead>
              <TableHead>Role &amp; Scope</TableHead>
              <TableHead>Order No.</TableHead>
              <TableHead>Effective Dates</TableHead>
              <TableHead>ERP Account</TableHead>
              <TableHead>Status</TableHead>
              <TableHead className="text-right">Actions</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {isLoading ? (
              <TableRow>
                <TableCell colSpan={8} className="py-8 text-center text-sm text-muted-foreground">
                  Loading appointments...
                </TableCell>
              </TableRow>
            ) : filteredAppointments.length === 0 ? (
              <TableRow>
                <TableCell colSpan={8} className="py-8 text-center text-sm text-muted-foreground">
                  No appointments match the current filter.
                </TableCell>
              </TableRow>
            ) : (
              filteredAppointments.map((appt) => (
                <TableRow key={appt.id}>
                  <TableCell>
                    <div className="font-medium">{appt.officialName}</div>
                    <div className="text-xs text-muted-foreground">
                      {[appt.officialPosition, appt.officeOrUnitName].filter(Boolean).join(' · ') ||
                        '—'}
                    </div>
                  </TableCell>
                  <TableCell className="text-sm">{appt.committeeName || '—'}</TableCell>
                  <TableCell>
                    <div className="text-sm font-medium">
                      {appt.customRoleLabel ||
                        BAC_APPOINTMENT_ROLE_LABELS[appt.appointmentRole] ||
                        appt.appointmentRole}
                    </div>
                    <div className="text-xs text-muted-foreground">
                      {BAC_APPOINTMENT_SCOPE_LABELS[appt.scope] ?? appt.scope}
                    </div>
                  </TableCell>
                  <TableCell className="font-mono text-xs">{appt.appointmentOrderNumber}</TableCell>
                  <TableCell className="text-xs">
                    {appt.effectiveFrom} → {appt.effectiveTo || 'Open-ended'}
                  </TableCell>
                  <TableCell>
                    <Badge variant={appt.userId ? 'outline' : 'secondary'}>
                      {appt.userId ? 'Linked' : 'Unlinked'}
                    </Badge>
                  </TableCell>
                  <TableCell>
                    <span
                      className={`inline-flex items-center rounded-full border px-2 py-0.5 text-xs font-medium ${STATUS_BADGE_CLASS[appt.status]}`}
                    >
                      {appt.status}
                    </span>
                  </TableCell>
                  <TableCell className="text-right">
                    <Button
                      variant="outline"
                      size="sm"
                      onClick={() => {
                        setSelectedId(appt.id)
                        setDetailTab('overview')
                      }}
                    >
                      Manage
                    </Button>
                  </TableCell>
                </TableRow>
              ))
            )}
          </TableBody>
        </Table>
      </div>

      <CreateAppointmentDialog
        open={createOpen}
        onOpenChange={setCreateOpen}
        activeCommittees={activeCommittees}
        defaultCommitteeId={committeeFilter}
        erpUsers={erpUsers}
        userDirectoryUnavailable={userDirectoryUnavailable}
        onCreated={(created) => {
          invalidateAppointmentQueries(created.id)
          setSelectedId(created.id)
          setDetailTab('overview')
        }}
      />

      <AppointmentDetailDialog
        appointmentId={selectedId}
        tab={detailTab}
        onTabChange={setDetailTab}
        onClose={() => setSelectedId(null)}
        canManage={canManage}
        projects={projects}
        erpUsers={erpUsers}
        onOpenLinkUser={(appt) => setLinkTarget(appt)}
        onOpenSupersede={(appt) => setSupersedeTarget(appt)}
        onOpenRevoke={(appt) => setRevokeTarget(appt)}
        onMutated={(id) => invalidateAppointmentQueries(id)}
      />

      <LinkAppointmentUserDialog
        open={Boolean(linkTarget)}
        onOpenChange={(open) => {
          if (!open) setLinkTarget(null)
        }}
        appointmentId={linkTarget?.id ?? null}
        initialUserId={linkTarget?.userId}
        erpUsers={erpUsers}
        userDirectoryUnavailable={userDirectoryUnavailable}
        onLinked={(updated) => invalidateAppointmentQueries(updated.id)}
      />

      <SupersedeAppointmentDialog
        open={Boolean(supersedeTarget)}
        onOpenChange={(open) => {
          if (!open) setSupersedeTarget(null)
        }}
        priorAppointment={supersedeTarget}
        onSuperseded={(replacement) => {
          invalidateAppointmentQueries(supersedeTarget?.id)
          invalidateAppointmentQueries(replacement.id)
          setSelectedId(replacement.id)
          setDetailTab('history')
        }}
      />

      <RevokeAppointmentDialog
        open={Boolean(revokeTarget)}
        onOpenChange={(open) => {
          if (!open) setRevokeTarget(null)
        }}
        appointmentId={revokeTarget?.id ?? null}
        onRevoked={(updated) => invalidateAppointmentQueries(updated.id)}
      />
    </div>
  )
}
