import React, { useMemo, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Building2, Edit3, Plus, Search, ShieldAlert } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/badge'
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
    error,
    refetch,
  } = useQuery({
    queryKey: ['bac-committees', activeOnly],
    queryFn: () => bacTwgApi.getCommittees(activeOnly),
  })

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

  return (
    <div className="space-y-4">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div className="flex flex-1 flex-wrap items-center gap-3">
          <div className="relative w-full sm:w-72">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
            <Input
              aria-label="Search committees"
              placeholder="Search by name, code, or classification..."
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              className="pl-9"
            />
          </div>
          <label className="flex items-center gap-2 text-sm text-muted-foreground">
            <Switch
              checked={activeOnly}
              onCheckedChange={setActiveOnly}
              aria-label="Active committees only"
            />
            <span>Active only</span>
          </label>
        </div>

        {canManage && (
          <Button onClick={openCreate} className="gap-2 self-start sm:self-auto">
            <Plus className="h-4 w-4" />
            Create Committee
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
              <TableHead>Code</TableHead>
              <TableHead>Committee Name</TableHead>
              <TableHead>Type</TableHead>
              <TableHead>Classification</TableHead>
              <TableHead>Status</TableHead>
              <TableHead className="text-right">Active Appointments</TableHead>
              <TableHead className="text-right">Actions</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {isLoading ? (
              <TableRow>
                <TableCell colSpan={7} className="py-8 text-center text-sm text-muted-foreground">
                  Loading committees...
                </TableCell>
              </TableRow>
            ) : filtered.length === 0 ? (
              <TableRow>
                <TableCell colSpan={7} className="py-8 text-center text-sm text-muted-foreground">
                  <div className="flex flex-col items-center gap-2">
                    <Building2 className="h-6 w-6 opacity-50" />
                    <span>No committees found.</span>
                  </div>
                </TableCell>
              </TableRow>
            ) : (
              filtered.map((committee) => (
                <TableRow key={committee.id}>
                  <TableCell className="font-mono text-xs font-medium">{committee.code}</TableCell>
                  <TableCell>
                    <div className="font-medium">{committee.name}</div>
                    {committee.description && (
                      <div className="line-clamp-1 text-xs text-muted-foreground">
                        {committee.description}
                      </div>
                    )}
                  </TableCell>
                  <TableCell className="text-sm">
                    {BAC_COMMITTEE_TYPE_LABELS[committee.committeeType] ?? committee.committeeType}
                  </TableCell>
                  <TableCell className="text-sm text-muted-foreground">
                    {committee.customClassification || '—'}
                  </TableCell>
                  <TableCell>
                    <Badge variant={committee.isActive ? 'default' : 'secondary'}>
                      {committee.isActive ? 'Active' : 'Inactive'}
                    </Badge>
                  </TableCell>
                  <TableCell className="text-right font-medium">
                    {committee.activeAppointmentCount}
                  </TableCell>
                  <TableCell className="text-right">
                    <div className="flex justify-end gap-2">
                      {onSelectCommittee && (
                        <Button
                          variant="ghost"
                          size="sm"
                          onClick={() => onSelectCommittee(committee.id)}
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
                        >
                          <Edit3 className="mr-1.5 h-3.5 w-3.5" />
                          Edit
                        </Button>
                      )}
                    </div>
                  </TableCell>
                </TableRow>
              ))
            )}
          </TableBody>
        </Table>
      </div>

      <Dialog open={dialogOpen} onOpenChange={setDialogOpen}>
        <DialogContent className="sm:max-w-lg">
          <DialogHeader>
            <DialogTitle>{editing ? 'Edit Committee' : 'Create Committee'}</DialogTitle>
            <DialogDescription>
              {editing
                ? 'Update committee details or active status. Deactivating a committee prevents new appointments and activation under it.'
                : 'Register a BAC, Technical Working Group (TWG), Secretariat, or other authorized agency committee.'}
            </DialogDescription>
          </DialogHeader>

          <form onSubmit={handleSubmit} className="space-y-4">
            {formError && (
              <div
                role="alert"
                className="rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm text-destructive"
              >
                {formError}
              </div>
            )}

            <div className="grid gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="committee-name">Committee Name *</Label>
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
                <Label htmlFor="committee-code">Committee Code *</Label>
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
                  <p className="text-xs text-muted-foreground">
                    Committee codes are immutable after creation.
                  </p>
                )}
              </div>
            </div>

            <div className="grid gap-4 sm:grid-cols-2">
              <div className="space-y-1.5">
                <Label htmlFor="committee-type">Committee Type *</Label>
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
                <Label htmlFor="committee-classification">Custom Classification</Label>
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
              <Label htmlFor="committee-description">Description</Label>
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
              <div className="flex items-center justify-between rounded-md border p-3">
                <div>
                  <Label htmlFor="committee-active" className="text-sm font-medium">
                    Active Committee
                  </Label>
                  <p className="text-xs text-muted-foreground">
                    Inactive committees preserve historical appointments but cannot accept new active ones.
                  </p>
                </div>
                <Switch
                  id="committee-active"
                  checked={form.isActive}
                  onCheckedChange={(checked) => setForm((f) => ({ ...f, isActive: checked }))}
                />
              </div>
            )}

            <DialogFooter>
              <Button
                type="button"
                variant="outline"
                onClick={() => setDialogOpen(false)}
                disabled={isSubmitting}
              >
                Cancel
              </Button>
              <Button type="submit" disabled={isSubmitting}>
                {isSubmitting ? 'Saving...' : editing ? 'Save Changes' : 'Create Committee'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
    </div>
  )
}
