import { useEffect, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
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
import { extractBacApiError, type BACAppointmentDto, type ErpUserOption } from '../types'

interface LinkAppointmentUserDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  appointmentId: string | null
  initialUserId?: string | null
  erpUsers: ErpUserOption[]
  userDirectoryUnavailable: boolean
  onLinked: (updated: BACAppointmentDto) => void
}

export function LinkAppointmentUserDialog({
  open,
  onOpenChange,
  appointmentId,
  initialUserId,
  erpUsers,
  userDirectoryUnavailable,
  onLinked,
}: LinkAppointmentUserDialogProps) {
  const [userId, setUserId] = useState(initialUserId || '')
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    if (open) {
      setUserId(initialUserId || '')
      setError(null)
    }
  }, [open, initialUserId])

  const linkMutation = useMutation({
    mutationFn: () => bacTwgApi.linkAppointmentUser(appointmentId!, userId.trim()),
    onSuccess: (updated) => {
      setError(null)
      onOpenChange(false)
      onLinked(updated)
    },
    onError: (err) => {
      setError(extractBacApiError(err, 'Unable to link ERP user account.').message)
    },
  })

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="p-0 gap-0 overflow-hidden bg-white sm:max-w-md">
        <DialogHeader className="p-6 bg-gradient-to-r from-primary/10 to-primary/5 border-b border-default-200">
          <DialogTitle className="text-lg font-extrabold text-default-900">
            Link ERP User Account
          </DialogTitle>
          <DialogDescription className="text-xs text-muted-foreground">
            Associate an active ERP user belonging to the current tenant. Official appointment
            identity remains unchanged.
          </DialogDescription>
        </DialogHeader>
        <div className="p-6 space-y-3">
          {error && (
            <div
              role="alert"
              className="rounded-md border border-destructive/40 bg-destructive/5 p-3 text-xs text-destructive"
            >
              {error}
            </div>
          )}
          <div className="space-y-1.5">
            <Label htmlFor="link-user-select" className="text-xs font-semibold">
              ERP User *
            </Label>
            {!userDirectoryUnavailable && erpUsers.length > 0 ? (
              <select
                id="link-user-select"
                value={userId}
                onChange={(e) => setUserId(e.target.value)}
                className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
              >
                <option value="">Select ERP user...</option>
                {erpUsers
                  .filter((u) => u.isActive)
                  .map((u) => (
                    <option key={u.id} value={u.id}>
                      {u.fullName} ({u.username || u.email})
                    </option>
                  ))}
              </select>
            ) : (
              <Input
                id="link-user-select"
                value={userId}
                onChange={(e) => setUserId(e.target.value)}
                placeholder="Enter tenant ERP User GUID"
              />
            )}
          </div>
        </div>
        <DialogFooter className="p-4 bg-default-50 border-t border-default-200 flex items-center justify-end gap-2">
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            Cancel
          </Button>
          <Button
            color="primary"
            className="font-semibold"
            onClick={() => {
              if (!appointmentId) return
              if (!userId.trim()) {
                setError('Please select or enter an ERP user ID.')
                return
              }
              linkMutation.mutate()
            }}
            disabled={linkMutation.isPending}
          >
            {linkMutation.isPending ? 'Linking...' : 'Link User'}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
