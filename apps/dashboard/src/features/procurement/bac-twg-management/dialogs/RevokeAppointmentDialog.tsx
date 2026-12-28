import { useEffect, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'
import { bacTwgApi } from '../api'
import { extractBacApiError, type BACAppointmentDto } from '../types'

interface RevokeAppointmentDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
  appointmentId: string | null
  onRevoked: (updated: BACAppointmentDto) => void
}

export function RevokeAppointmentDialog({
  open,
  onOpenChange,
  appointmentId,
  onRevoked,
}: RevokeAppointmentDialogProps) {
  const [orderNumber, setOrderNumber] = useState('')
  const [reason, setReason] = useState('')
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    if (open) {
      setOrderNumber('')
      setReason('')
      setError(null)
    }
  }, [open])

  const revokeMutation = useMutation({
    mutationFn: () =>
      bacTwgApi.revokeAppointment(appointmentId!, {
        revocationOrderNumber: orderNumber.trim() || null,
        reason: reason.trim(),
      }),
    onSuccess: (updated) => {
      setError(null)
      onOpenChange(false)
      onRevoked(updated)
    },
    onError: (err) => {
      setError(extractBacApiError(err, 'Unable to revoke appointment.').message)
    },
  })

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Revoke Official Appointment</DialogTitle>
          <DialogDescription>
            Revocation permanently closes this appointment while preserving the record and its
            supporting documents for audit history.
          </DialogDescription>
        </DialogHeader>
        <div className="space-y-3">
          {error && (
            <div
              role="alert"
              className="rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm text-destructive"
            >
              {error}
            </div>
          )}
          <div className="space-y-1.5">
            <Label htmlFor="revoke-order-no">Revocation Order Number (Optional)</Label>
            <Input
              id="revoke-order-no"
              value={orderNumber}
              onChange={(e) => setOrderNumber(e.target.value)}
              placeholder="e.g., SO-REV-2026-01"
              maxLength={120}
            />
          </div>
          <div className="space-y-1.5">
            <Label htmlFor="revoke-reason">Revocation Reason *</Label>
            <Textarea
              id="revoke-reason"
              value={reason}
              onChange={(e) => setReason(e.target.value)}
              placeholder="Specify the official reason for revocation..."
              rows={3}
              maxLength={1000}
            />
          </div>
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            Cancel
          </Button>
          <Button
            variant="destructive"
            onClick={() => {
              if (!appointmentId) return
              if (!reason.trim()) {
                setError('A revocation reason is required.')
                return
              }
              revokeMutation.mutate()
            }}
            disabled={revokeMutation.isPending}
          >
            {revokeMutation.isPending ? 'Revoking...' : 'Confirm Revocation'}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
