import { useMemo, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import {
  AlertCircle,
  Calendar,
  FileText,
  Link2,
  Plus,
  RefreshCw,
  Search,
  Settings2,
  UserCheck,
} from 'lucide-react'
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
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

  const committeeNameMap = useMemo(() => {
    const map = new Map<string, string>()
    for (const c of committees) {
      map.set(c.id, c.name)
    }
    return map
  }, [committees])

  const {
    data: appointments = [],
    isLoading,
    isFetching,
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
    return appointments.filter((a) => {
      const resolvedCommitteeName = a.committeeName || committeeNameMap.get(a.bacCommitteeId) || ''
      return (
        a.officialName.toLowerCase().includes(q) ||
        a.appointmentOrderNumber.toLowerCase().includes(q) ||
        resolvedCommitteeName.toLowerCase().includes(q) ||
        (a.officialPosition || '').toLowerCase().includes(q)
      )
    })
  }, [appointments, committeeNameMap, search])

  const invalidateAppointmentQueries = (id?: string | null) => {
    queryClient.invalidateQueries({ queryKey: ['bac-appointments'] })
    queryClient.invalidateQueries({ queryKey: ['bac-committees'] })
    if (id) {
      queryClient.invalidateQueries({ queryKey: ['bac-appointment-detail', id] })
      queryClient.invalidateQueries({ queryKey: ['bac-appointment-history', id] })
    }
  }

  const stats = useMemo(() => {
    const total = appointments.length
    const active = appointments.filter((a) => a.status === 'Active').length
    const draft = appointments.filter((a) => a.status === 'Draft').length
    const linked = appointments.filter((a) => Boolean(a.userId)).length
    return { total, active, draft, linked }
  }, [appointments])

  const queryError = error ? extractBacApiError(error, 'Failed to load appointments.') : null
  const hasFilters = Boolean(search.trim() || committeeFilter || statusFilter || asOfDateFilter)

  return (
    <div className="space-y-6">
      {/* 1. SUMMARY KPI CARDS (aligned with Bidding Evaluation) */}
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-blue-500">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">
              Total Appointments
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-extrabold text-default-900">{stats.total}</div>
            <p className="text-[11px] text-muted-foreground mt-1">Matching active query</p>
          </CardContent>
        </Card>

        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-emerald-500">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">
              Active Official
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-extrabold text-emerald-600">{stats.active}</div>
            <p className="text-[11px] text-muted-foreground mt-1">Currently effective</p>
          </CardContent>
        </Card>

        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-amber-500">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">
              Draft Pending
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-extrabold text-amber-600">{stats.draft}</div>
            <p className="text-[11px] text-muted-foreground mt-1">Awaiting activation</p>
          </CardContent>
        </Card>

        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-purple-500">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">
              ERP-Linked Accounts
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-extrabold text-purple-600">{stats.linked}</div>
            <p className="text-[11px] text-muted-foreground mt-1">
              Bound to tenant ERP users
            </p>
          </CardContent>
        </Card>
      </div>

      {queryError && (
        <Alert
          variant="outline"
          color="destructive"
          className="border-destructive/30 bg-destructive/5 text-destructive"
        >
          <AlertCircle className="h-4 w-4" />
          <AlertTitle className="text-xs font-bold">Failed to load appointments</AlertTitle>
          <AlertDescription className="text-xs mt-1 flex items-center justify-between gap-3">
            <span>{queryError.message}</span>
            <Button variant="outline" size="sm" onClick={() => refetch()} className="h-7 text-xs">
              Retry
            </Button>
          </AlertDescription>
        </Alert>
      )}

      {/* 2. APPOINTMENTS CARD & TABLE */}
      <Card className="border border-default-200 shadow-sm bg-white overflow-hidden">
        <CardHeader className="flex flex-col md:flex-row md:items-center justify-between gap-4 pb-4 border-b border-default-100 bg-default-50/50">
          <div>
            <CardTitle className="text-base font-bold text-default-900 flex items-center gap-2">
              <UserCheck className="h-5 w-5 text-purple-600" />
              Official BAC &amp; TWG Appointments
            </CardTitle>
            <CardDescription className="text-xs text-muted-foreground mt-0.5">
              Effective-dated appointment orders, lifecycle status, ERP user linkage, and
              procurement project assignments.
            </CardDescription>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <Button
              variant="outline"
              size="sm"
              onClick={() => void refetch()}
              disabled={isFetching}
              className="h-9 text-xs gap-1.5"
            >
              <RefreshCw className={`h-3.5 w-3.5 ${isFetching ? 'animate-spin' : ''}`} />
              Refresh
            </Button>
            {canManage && (
              <Button
                color="primary"
                size="sm"
                onClick={() => setCreateOpen(true)}
                className="h-9 text-xs font-bold gap-1.5 shadow-sm"
              >
                <Plus className="h-4 w-4" />
                Create Appointment
              </Button>
            )}
          </div>
        </CardHeader>

        {/* Filter Toolbar Strip */}
        <div className="px-6 py-3 border-b border-default-100 bg-default-50/30 space-y-2.5">
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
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
                className="h-9 pl-9 bg-white text-xs border-default-300"
              />
            </div>

            <select
              aria-label="Filter by committee"
              value={committeeFilter}
              onChange={(e) => setCommitteeFilter(e.target.value)}
              className="flex h-9 w-full rounded-md border border-default-300 bg-white px-3 py-1 text-xs shadow-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-primary/20"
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
              className="flex h-9 w-full rounded-md border border-default-300 bg-white px-3 py-1 text-xs shadow-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-primary/20"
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
              className="h-9 bg-white text-xs border-default-300"
            />
          </div>

          <div className="flex items-center justify-between text-xs text-muted-foreground">
            <span>
              Showing <strong className="text-default-900">{filteredAppointments.length}</strong> of{' '}
              {appointments.length} appointment{appointments.length === 1 ? '' : 's'}
            </span>
            {hasFilters && (
              <Button
                variant="ghost"
                size="sm"
                onClick={() => {
                  setSearch('')
                  setCommitteeFilter('')
                  setStatusFilter('')
                  setAsOfDateFilter('')
                }}
                className="h-7 px-2 text-xs text-muted-foreground hover:text-default-900"
              >
                Clear filters
              </Button>
            )}
          </div>
        </div>

        <CardContent className="p-0">
          {isLoading ? (
            <div className="w-full py-16 flex flex-col items-center justify-center gap-3">
              <RefreshCw className="h-7 w-7 animate-spin text-primary" />
              <p className="text-xs text-muted-foreground">Loading appointments...</p>
            </div>
          ) : filteredAppointments.length === 0 ? (
            <div className="p-12 text-center text-muted-foreground space-y-3">
              <FileText className="h-10 w-10 mx-auto text-default-300" />
              <div className="space-y-1">
                <p className="text-sm font-semibold text-default-700">
                  {hasFilters
                    ? 'No Appointments Match the Current Filter'
                    : 'No Official Appointments Recorded Yet'}
                </p>
                <p className="text-xs text-muted-foreground max-w-md mx-auto">
                  {hasFilters
                    ? 'Adjust your committee, status, date, or search filters to view other appointment records.'
                    : 'Record an official BAC, TWG, or Secretariat appointment with its Special Order reference and effective dates to get started.'}
                </p>
              </div>
              {!hasFilters && canManage && (
                <Button
                  color="primary"
                  size="sm"
                  onClick={() => setCreateOpen(true)}
                  className="h-8 text-xs font-semibold gap-1.5 mt-1"
                >
                  <Plus className="h-3.5 w-3.5" />
                  Create First Appointment
                </Button>
              )}
            </div>
          ) : (
            <Table>
              <TableHeader className="bg-default-50/70">
                <TableRow>
                  <TableHead className="font-bold text-default-900 text-xs">
                    Official Appointee
                  </TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">Committee</TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">
                    Role &amp; Scope
                  </TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">Order No.</TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">
                    Effective Dates
                  </TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">ERP Account</TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">Status</TableHead>
                  <TableHead className="text-right font-bold text-default-900 text-xs">
                    Actions
                  </TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {filteredAppointments.map((appt) => (
                  <TableRow
                    key={appt.id}
                    className={`transition-colors ${
                      appt.status === 'Active'
                        ? 'bg-emerald-50/20 hover:bg-emerald-50/40'
                        : appt.status === 'Revoked'
                          ? 'bg-destructive/5 hover:bg-destructive/10'
                          : 'hover:bg-default-50/60'
                    }`}
                  >
                    <TableCell>
                      <div className="font-bold text-xs text-default-900">{appt.officialName}</div>
                      <div className="text-[11px] text-muted-foreground mt-0.5">
                        {[appt.officialPosition, appt.officeOrUnitName]
                          .filter(Boolean)
                          .join(' · ') || '—'}
                      </div>
                    </TableCell>
                    <TableCell className="text-xs font-medium text-default-800">
                      {appt.committeeName || committeeNameMap.get(appt.bacCommitteeId) || '—'}
                    </TableCell>
                    <TableCell>
                      <div className="text-xs font-semibold text-default-900">
                        {appt.customRoleLabel ||
                          BAC_APPOINTMENT_ROLE_LABELS[appt.appointmentRole] ||
                          appt.appointmentRole}
                      </div>
                      <div className="text-[11px] text-muted-foreground">
                        {BAC_APPOINTMENT_SCOPE_LABELS[appt.scope] ?? appt.scope}
                      </div>
                    </TableCell>
                    <TableCell>
                      <Badge
                        variant="outline"
                        className="font-mono text-[11px] font-medium bg-default-50 text-default-800 border-default-200"
                      >
                        {appt.appointmentOrderNumber}
                      </Badge>
                    </TableCell>
                    <TableCell className="text-xs text-default-700 whitespace-nowrap">
                      <span className="inline-flex items-center gap-1">
                        <Calendar className="h-3.5 w-3.5 text-muted-foreground shrink-0" />
                        {appt.effectiveFrom} → {appt.effectiveTo || 'Open-ended'}
                      </span>
                    </TableCell>
                    <TableCell>
                      {appt.userId ? (
                        <Badge
                          variant="outline"
                          className="border-purple-200 bg-purple-50 text-purple-700 text-[10px] font-semibold gap-1"
                        >
                          <Link2 className="h-3 w-3" />
                          Linked
                        </Badge>
                      ) : (
                        <Badge
                          variant="outline"
                          className="border-default-200 bg-default-100 text-muted-foreground text-[10px] font-medium"
                        >
                          Unlinked
                        </Badge>
                      )}
                    </TableCell>
                    <TableCell>
                      <Badge
                        variant="outline"
                        className={`text-[10px] font-bold ${STATUS_BADGE_CLASS[appt.status]}`}
                      >
                        {appt.status}
                      </Badge>
                    </TableCell>
                    <TableCell className="text-right">
                      <Button
                        variant="outline"
                        size="sm"
                        onClick={() => {
                          setSelectedId(appt.id)
                          setDetailTab('overview')
                        }}
                        className="h-8 text-xs gap-1.5"
                      >
                        <Settings2 className="h-3.5 w-3.5" />
                        Manage
                      </Button>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </CardContent>
      </Card>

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
