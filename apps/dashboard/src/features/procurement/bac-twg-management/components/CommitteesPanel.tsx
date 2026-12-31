import React, { useMemo, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  AlertCircle,
  Building2,
  CheckCircle2,
  Edit3,
  Plus,
  RefreshCw,
  Search,
  Users,
  XCircle,
} from 'lucide-react'
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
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
  BAC_COMMITTEE_TYPE_LABELS,
  extractBacApiError,
  type BACCommitteeDto,
  type BACCommitteeType,
} from '../types'

interface CommitteesPanelProps {
  canManage: boolean
  onSelectCommittee?: (committeeId: string) => void
}

interface CommitteeFormState {
  name: string
  code: string
  committeeType: BACCommitteeType
  customClassification: string
  description: string
  isActive: boolean
}

const EMPTY_FORM: CommitteeFormState = {
  name: '',
  code: '',
  committeeType: 'BAC',
  customClassification: '',
  description: '',
  isActive: true,
}

export function CommitteesPanel({ canManage, onSelectCommittee }: CommitteesPanelProps) {
  const queryClient = useQueryClient()
  const [activeOnly, setActiveOnly] = useState(false)
  const [search, setSearch] = useState('')
  const [dialogOpen, setDialogOpen] = useState(false)
  const [editing, setEditing] = useState<BACCommitteeDto | null>(null)
  const [form, setForm] = useState<CommitteeFormState>(EMPTY_FORM)
  const [formError, setFormError] = useState<string | null>(null)

  const {
    data: committees = [],
    isLoading,
    isFetching,
    error,
    refetch,
  } = useQuery({
    queryKey: ['bac-committees', activeOnly],
    queryFn: () => bacTwgApi.getCommittees(activeOnly),
  })

  const stats = useMemo(() => {
    const total = committees.length
    const active = committees.filter((c) => c.isActive).length
    const bacCount = committees.filter((c) => c.committeeType === 'BAC').length
    const twgAndSecCount = committees.filter(
      (c) => c.committeeType === 'TWG' || c.committeeType === 'Secretariat',
    ).length
    const activeAppointments = committees.reduce(
      (sum, c) => sum + (c.activeAppointmentCount || 0),
      0,
    )
    return { total, active, bacCount, twgAndSecCount, activeAppointments }
  }, [committees])

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase()
    if (!q) return committees
    return committees.filter(
      (c) =>
        c.name.toLowerCase().includes(q) ||
        c.code.toLowerCase().includes(q) ||
        (c.customClassification || '').toLowerCase().includes(q),
    )
  }, [committees, search])

  const createMutation = useMutation({
    mutationFn: () =>
      bacTwgApi.createCommittee({
        name: form.name.trim(),
        code: form.code.trim().toUpperCase(),
        committeeType: form.committeeType,
        customClassification: form.customClassification.trim() || null,
        description: form.description.trim() || null,
      }),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['bac-committees'] })
      setDialogOpen(false)
      setFormError(null)
    },
    onError: (err) => {
      setFormError(extractBacApiError(err, 'Unable to create committee.').message)
    },
  })

  const updateMutation = useMutation({
    mutationFn: () =>
      bacTwgApi.updateCommittee(editing!.id, {
        name: form.name.trim(),
        committeeType: form.committeeType,
        customClassification: form.customClassification.trim() || null,
        description: form.description.trim() || null,
        isActive: form.isActive,
      }),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['bac-committees'] })
      queryClient.invalidateQueries({ queryKey: ['bac-appointments'] })
      setDialogOpen(false)
      setEditing(null)
      setFormError(null)
    },
    onError: (err) => {
      setFormError(extractBacApiError(err, 'Unable to update committee.').message)
    },
  })

  const openCreate = () => {
    setEditing(null)
    setForm(EMPTY_FORM)
    setFormError(null)
    setDialogOpen(true)
  }

  const openEdit = (committee: BACCommitteeDto) => {
    setEditing(committee)
    setForm({
      name: committee.name,
      code: committee.code,
      committeeType: committee.committeeType,
      customClassification: committee.customClassification || '',
      description: committee.description || '',
      isActive: committee.isActive,
    })
    setFormError(null)
    setDialogOpen(true)
  }

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault()
    setFormError(null)

    if (!form.name.trim()) {
      setFormError('Committee name is required.')
      return
    }
    if (!editing && !form.code.trim()) {
      setFormError('Committee code is required.')
      return
    }

    if (!editing) {
      const normalized = form.code.trim().toUpperCase()
      const duplicateLocal = committees.some(
        (c) => c.code.toUpperCase() === normalized,
      )
      if (duplicateLocal) {
        setFormError(`A committee with code "${normalized}" already exists in this tenant.`)
        return
      }
      createMutation.mutate()
    } else {
      updateMutation.mutate()
    }
  }

  const queryError = error ? extractBacApiError(error, 'Failed to load committees.') : null
  const isSubmitting = createMutation.isPending || updateMutation.isPending
  const hasFilters = Boolean(search.trim()) || activeOnly

  return (
    <div className="space-y-6">
      {/* 1. SUMMARY KPI CARDS (aligned with Bidding Evaluation) */}
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-blue-500">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">
              Total Committees
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-extrabold text-default-900">{stats.total}</div>
            <p className="text-[11px] text-muted-foreground mt-1">
              Registered in current tenant
            </p>
          </CardContent>
        </Card>

        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-emerald-500">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">
              Active Committees
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-extrabold text-emerald-600">{stats.active}</div>
            <p className="text-[11px] text-muted-foreground mt-1">
              Open for official appointments
            </p>
          </CardContent>
        </Card>

        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-purple-500">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">
              BAC / TWG &amp; Secretariat
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-extrabold text-default-900">
              {stats.bacCount}{' '}
              <span className="text-sm font-semibold text-muted-foreground">
                / {stats.twgAndSecCount}
              </span>
            </div>
            <p className="text-[11px] text-muted-foreground mt-1">
              Primary BAC vs. support units
            </p>
          </CardContent>
        </Card>

        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-amber-500">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">
              Active Appointments
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-2xl font-extrabold text-amber-600">
              {stats.activeAppointments}
            </div>
            <p className="text-[11px] text-muted-foreground mt-1">
              Across listed committees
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
          <AlertTitle className="text-xs font-bold">Failed to load committees</AlertTitle>
          <AlertDescription className="text-xs mt-1 flex items-center justify-between gap-3">
            <span>{queryError.message}</span>
            <Button variant="outline" size="sm" onClick={() => refetch()} className="h-7 text-xs">
              Retry
            </Button>
          </AlertDescription>
        </Alert>
      )}

      {/* 2. COMMITTEES CARD & TABLE */}
      <Card className="border border-default-200 shadow-sm bg-white overflow-hidden">
        <CardHeader className="flex flex-col md:flex-row md:items-center justify-between gap-4 pb-4 border-b border-default-100 bg-default-50/50">
          <div>
            <CardTitle className="text-base font-bold text-default-900 flex items-center gap-2">
              <Building2 className="h-5 w-5 text-primary" />
              Agency BAC, TWG &amp; Secretariat Registry
            </CardTitle>
            <CardDescription className="text-xs text-muted-foreground mt-0.5">
              Official committees authorized to hold BAC, Technical Working Group, and Secretariat
              appointments.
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
                onClick={openCreate}
                className="h-9 text-xs font-bold gap-1.5 shadow-sm"
              >
                <Plus className="h-4 w-4" />
                Create Committee
              </Button>
            )}
          </div>
        </CardHeader>

        {/* Filter Toolbar Strip */}
        <div className="px-6 py-3 border-b border-default-100 bg-default-50/30 flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
          <div className="flex flex-1 flex-wrap items-center gap-3">
            <div className="relative w-full sm:w-80">
              <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
              <Input
                aria-label="Search committees"
                placeholder="Search by name, code, or classification..."
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                className="h-9 pl-9 bg-white text-xs border-default-300"
              />
            </div>
            <label className="flex items-center gap-2 text-xs font-medium text-default-700 cursor-pointer">
              <Switch
                checked={activeOnly}
                onCheckedChange={setActiveOnly}
                aria-label="Active committees only"
              />
              <span>Active only</span>
            </label>
            {hasFilters && (
              <Button
                variant="ghost"
                size="sm"
                onClick={() => {
                  setSearch('')
                  setActiveOnly(false)
                }}
                className="h-8 text-xs text-muted-foreground hover:text-default-900"
              >
                Clear filters
              </Button>
            )}
          </div>
          <span className="text-xs text-muted-foreground">
            Showing <strong className="text-default-900">{filtered.length}</strong> of{' '}
            {committees.length}
          </span>
        </div>

        <CardContent className="p-0">
          {isLoading ? (
            <div className="w-full py-16 flex flex-col items-center justify-center gap-3">
              <RefreshCw className="h-7 w-7 animate-spin text-primary" />
              <p className="text-xs text-muted-foreground">Loading committees...</p>
            </div>
          ) : filtered.length === 0 ? (
            <div className="p-12 text-center text-muted-foreground space-y-3">
              <Building2 className="h-10 w-10 mx-auto text-default-300" />
              <div className="space-y-1">
                <p className="text-sm font-semibold text-default-700">
                  {hasFilters ? 'No Committees Match Your Filter' : 'No Committees Registered Yet'}
                </p>
                <p className="text-xs text-muted-foreground max-w-md mx-auto">
                  {hasFilters
                    ? 'Try clearing your search term or disabling the Active only toggle.'
                    : 'Register your agency BAC, Technical Working Group (TWG), or Secretariat committee first before recording official appointments.'}
                </p>
              </div>
              {!hasFilters && canManage && (
                <Button
                  color="primary"
                  size="sm"
                  onClick={openCreate}
                  className="h-8 text-xs font-semibold gap-1.5 mt-1"
                >
                  <Plus className="h-3.5 w-3.5" />
                  Create First Committee
                </Button>
              )}
            </div>
          ) : (
            <Table>
              <TableHeader className="bg-default-50/70">
                <TableRow>
                  <TableHead className="font-bold text-default-900 text-xs">Code</TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">Committee Name</TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">Type</TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">Classification</TableHead>
                  <TableHead className="font-bold text-default-900 text-xs">Status</TableHead>
                  <TableHead className="text-right font-bold text-default-900 text-xs">
                    Active Appointments
                  </TableHead>
                  <TableHead className="text-right font-bold text-default-900 text-xs">Actions</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {filtered.map((committee) => (
                  <TableRow
                    key={committee.id}
                    className="transition-colors hover:bg-default-50/60"
                  >
                    <TableCell>
                      <Badge
                        variant="outline"
                        className="font-mono text-[11px] font-semibold bg-default-50 text-default-800 border-default-200"
                      >
                        {committee.code}
                      </Badge>
                    </TableCell>
                    <TableCell>
                      <div className="font-bold text-xs text-default-900">{committee.name}</div>
                      {committee.description && (
                        <div className="line-clamp-1 text-[11px] text-muted-foreground mt-0.5 max-w-md">
                          {committee.description}
                        </div>
                      )}
                    </TableCell>
                    <TableCell className="text-xs font-medium text-default-800">
                      {BAC_COMMITTEE_TYPE_LABELS[committee.committeeType] ?? committee.committeeType}
                    </TableCell>
                    <TableCell className="text-xs text-muted-foreground">
                      {committee.customClassification || '—'}
                    </TableCell>
                    <TableCell>
                      {committee.isActive ? (
                        <Badge
                          variant="outline"
                          className="border-emerald-200 bg-emerald-50 text-emerald-700 text-[10px] font-bold gap-1"
                        >
                          <CheckCircle2 className="h-3 w-3" />
                          Active
                        </Badge>
                      ) : (
                        <Badge
                          variant="outline"
                          className="border-default-200 bg-default-100 text-muted-foreground text-[10px] font-semibold gap-1"
                        >
                          <XCircle className="h-3 w-3" />
                          Inactive
                        </Badge>
                      )}
                    </TableCell>
                    <TableCell className="text-right">
                      <span className="inline-flex items-center justify-end gap-1 text-xs font-bold text-default-900">
                        <Users className="h-3.5 w-3.5 text-muted-foreground" />
                        {committee.activeAppointmentCount}
                      </span>
                    </TableCell>
                    <TableCell className="text-right">
                      <div className="flex justify-end gap-1.5">
                        {onSelectCommittee && (
                          <Button
                            variant="outline"
                            size="sm"
                            onClick={() => onSelectCommittee(committee.id)}
                            className="h-8 text-xs"
                          >
                            Appointments
                          </Button>
                        )}
                        {canManage && (
                          <Button
                            variant="outline"
                            size="sm"
                            onClick={() => openEdit(committee)}
                            aria-label={`Edit ${committee.name}`}
                            className="h-8 text-xs"
                          >
                            <Edit3 className="mr-1.5 h-3.5 w-3.5" />
                            Edit
                          </Button>
                        )}
                      </div>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </CardContent>
      </Card>

      <Dialog open={dialogOpen} onOpenChange={setDialogOpen}>
        <DialogContent className="p-0 gap-0 overflow-hidden bg-white sm:max-w-lg">
          <form onSubmit={handleSubmit}>
            <DialogHeader className="p-6 bg-gradient-to-r from-primary/10 to-primary/5 border-b border-default-200">
              <DialogTitle className="text-lg font-extrabold text-default-900 flex items-center gap-2">
                <Building2 className="h-5 w-5 text-primary" />
                {editing ? 'Edit Committee' : 'Create Committee'}
              </DialogTitle>
              <DialogDescription className="text-xs text-muted-foreground">
                {editing
                  ? 'Update committee details or active status. Deactivating a committee prevents new appointments and activation under it.'
                  : 'Register a BAC, Technical Working Group (TWG), Secretariat, or other authorized agency committee.'}
              </DialogDescription>
            </DialogHeader>

            <div className="p-6 space-y-4 max-h-[70vh] overflow-y-auto">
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
                  <Label htmlFor="committee-name" className="text-xs font-semibold">
                    Committee Name *
                  </Label>
                  <Input
                    id="committee-name"
                    value={form.name}
                    onChange={(e) => setForm((f) => ({ ...f, name: e.target.value }))}
                    placeholder="e.g., Goods & Services BAC"
                    maxLength={200}
                    required
                  />
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="committee-code" className="text-xs font-semibold">
                    Committee Code *
                  </Label>
                  <Input
                    id="committee-code"
                    value={form.code}
                    onChange={(e) => setForm((f) => ({ ...f, code: e.target.value.toUpperCase() }))}
                    placeholder="e.g., BAC-GOODS"
                    maxLength={64}
                    disabled={Boolean(editing)}
                    required={!editing}
                  />
                  {editing && (
                    <p className="text-[11px] text-muted-foreground">
                      Committee codes are immutable after creation.
                    </p>
                  )}
                </div>
              </div>

              <div className="grid gap-4 sm:grid-cols-2">
                <div className="space-y-1.5">
                  <Label htmlFor="committee-type" className="text-xs font-semibold">
                    Committee Type *
                  </Label>
                  <select
                    id="committee-type"
                    value={form.committeeType}
                    onChange={(e) =>
                      setForm((f) => ({ ...f, committeeType: e.target.value as BACCommitteeType }))
                    }
                    className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
                  >
                    {(Object.keys(BAC_COMMITTEE_TYPE_LABELS) as BACCommitteeType[]).map((key) => (
                      <option key={key} value={key}>
                        {BAC_COMMITTEE_TYPE_LABELS[key]}
                      </option>
                    ))}
                  </select>
                </div>

                <div className="space-y-1.5">
                  <Label htmlFor="committee-classification" className="text-xs font-semibold">
                    Custom Classification
                  </Label>
                  <Input
                    id="committee-classification"
                    value={form.customClassification}
                    onChange={(e) =>
                      setForm((f) => ({ ...f, customClassification: e.target.value }))
                    }
                    placeholder="Optional (e.g., Infrastructure BAC)"
                    maxLength={150}
                  />
                </div>
              </div>

              <div className="space-y-1.5">
                <Label htmlFor="committee-description" className="text-xs font-semibold">
                  Description
                </Label>
                <Textarea
                  id="committee-description"
                  value={form.description}
                  onChange={(e) => setForm((f) => ({ ...f, description: e.target.value }))}
                  placeholder="Optional scope or mandate notes..."
                  rows={3}
                  maxLength={1000}
                />
              </div>

              {editing && (
                <div className="flex items-center justify-between rounded-lg border border-default-200 bg-default-50/60 p-3">
                  <div>
                    <Label htmlFor="committee-active" className="text-xs font-semibold">
                      Active Committee
                    </Label>
                    <p className="text-[11px] text-muted-foreground mt-0.5">
                      Inactive committees preserve historical appointments but cannot accept new
                      active ones.
                    </p>
                  </div>
                  <Switch
                    id="committee-active"
                    checked={form.isActive}
                    onCheckedChange={(checked) => setForm((f) => ({ ...f, isActive: checked }))}
                  />
                </div>
              )}
            </div>

            <DialogFooter className="p-4 bg-default-50 border-t border-default-200 flex items-center justify-end gap-2">
              <Button
                type="button"
                variant="outline"
                onClick={() => setDialogOpen(false)}
                disabled={isSubmitting}
              >
                Cancel
              </Button>
              <Button type="submit" color="primary" disabled={isSubmitting} className="font-semibold">
                {isSubmitting ? 'Saving...' : editing ? 'Save Changes' : 'Create Committee'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
    </div>
  )
}
