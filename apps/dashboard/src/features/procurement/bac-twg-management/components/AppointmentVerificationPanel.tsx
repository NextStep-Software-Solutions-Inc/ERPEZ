import { useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { CheckCircle2, Info, ShieldAlert, XCircle } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/badge'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Switch } from '@/components/ui/switch'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { bacTwgApi } from '../api'
import {
  BAC_APPOINTMENT_ROLE_LABELS,
  classifyVerificationResult,
  extractBacApiError,
  type BacAppointmentVerificationResult,
} from '../types'

const CATEGORY_COPY: Record<
  ReturnType<typeof classifyVerificationResult>,
  { label: string; tone: 'success' | 'warning' | 'danger' }
> = {
  valid: { label: 'Valid Official Appointment', tone: 'success' },
  missing_project_assignment: { label: 'Missing Project Assignment', tone: 'warning' },
  expired: { label: 'Expired or Outside Effective Dates', tone: 'warning' },
  revoked_or_superseded: { label: 'Revoked or Superseded Appointment', tone: 'danger' },
  no_appointment: { label: 'No Valid Official Appointment', tone: 'danger' },
}

export function AppointmentVerificationPanel() {
  const [procurementProjectId, setProcurementProjectId] = useState('')
  const [requireProjectAssignment, setRequireProjectAssignment] = useState(false)
  const [asOfDate, setAsOfDate] = useState('')
  const [result, setResult] = useState<BacAppointmentVerificationResult | null>(null)
  const [errorMessage, setErrorMessage] = useState<string | null>(null)

  const { data: projects = [] } = useQuery({
    queryKey: ['bac-procurement-projects-options'],
    queryFn: () => bacTwgApi.getProcurementProjects(),
  })

  const verifyMutation = useMutation({
    mutationFn: () =>
      bacTwgApi.verifyMyAppointment({
        procurementProjectId: procurementProjectId || undefined,
        requireProjectAssignment,
        asOfDate: asOfDate || undefined,
      }),
    onSuccess: (data) => {
      setErrorMessage(null)
      setResult(data)
    },
    onError: (err) => {
      setResult(null)
      setErrorMessage(extractBacApiError(err, 'Unable to verify appointment status.').message)
    },
  })

  const category = result ? classifyVerificationResult(result) : null
  const categoryMeta = category ? CATEGORY_COPY[category] : null

  return (
    <div className="space-y-4">
      <div className="flex items-start gap-2.5 rounded-md border bg-muted/40 p-3 text-sm text-muted-foreground">
        <Info className="mt-0.5 h-4 w-4 shrink-0 text-primary" />
        <p>
          <strong>Official Appointment vs. ERP Permissions:</strong> Holding ERP application permissions
          (such as <code>procurement.bac.manage</code>) does <strong>not</strong> constitute proof of an
          official BAC/TWG appointment. Verification checks your linked, active, effective-dated official
          appointment record and does not grant or modify any ERP permissions.
        </p>
      </div>

      <Card>
        <CardHeader>
          <CardTitle className="text-base">Verify My Official BAC/TWG Appointment</CardTitle>
          <CardDescription>
            Check whether your currently signed-in ERP account holds a valid official appointment in the
            active tenant, optionally scoped to a specific procurement project and date.
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-4">
          <div className="grid gap-4 sm:grid-cols-3">
            <div className="space-y-1.5">
              <Label htmlFor="verify-project">Procurement Project (Optional)</Label>
              <select
                id="verify-project"
                value={procurementProjectId}
                onChange={(e) => setProcurementProjectId(e.target.value)}
                className="flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-xs focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
              >
                <option value="">Any / Committee-level check</option>
                {projects.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.contractNo ? `${p.contractNo} — ${p.title}` : p.title}
                  </option>
                ))}
              </select>
            </div>

            <div className="space-y-1.5">
              <Label htmlFor="verify-asof">As-Of Date (Optional)</Label>
              <Input
                id="verify-asof"
                type="date"
                value={asOfDate}
                onChange={(e) => setAsOfDate(e.target.value)}
              />
            </div>

            <div className="flex items-end pb-1">
              <label className="flex items-center gap-2 text-sm">
                <Switch
                  checked={requireProjectAssignment}
                  onCheckedChange={setRequireProjectAssignment}
                  aria-label="Require explicit project assignment"
                />
                <span>Require project assignment</span>
              </label>
            </div>
          </div>

          <Button
            onClick={() => verifyMutation.mutate()}
            disabled={verifyMutation.isPending}
          >
            {verifyMutation.isPending ? 'Verifying...' : 'Run Verification'}
          </Button>

          {errorMessage && (
            <div
              role="alert"
              className="flex items-start gap-2 rounded-md border border-destructive/40 bg-destructive/5 p-3 text-sm text-destructive"
            >
              <ShieldAlert className="mt-0.5 h-4 w-4 shrink-0" />
              <span>{errorMessage}</span>
            </div>
          )}

          {result && categoryMeta && (
            <div
              data-testid="verification-result"
              className={`rounded-md border p-4 ${
                categoryMeta.tone === 'success'
                  ? 'border-emerald-500/40 bg-emerald-500/5'
                  : categoryMeta.tone === 'warning'
                    ? 'border-amber-500/40 bg-amber-500/5'
                    : 'border-destructive/40 bg-destructive/5'
              }`}
            >
              <div className="flex flex-wrap items-center gap-2">
                {result.isVerified ? (
                  <CheckCircle2 className="h-5 w-5 text-emerald-600" />
                ) : (
                  <XCircle className="h-5 w-5 text-destructive" />
                )}
                <span className="font-semibold">{categoryMeta.label}</span>
                <Badge variant={result.isVerified ? 'default' : 'destructive'}>
                  {result.isVerified ? 'VERIFIED' : 'NOT VERIFIED'}
                </Badge>
              </div>

              {result.isVerified ? (
                <dl className="mt-3 grid gap-2 text-sm sm:grid-cols-3">
                  <div>
                    <dt className="text-xs text-muted-foreground">Official Name</dt>
                    <dd className="font-medium">{result.officialName || '—'}</dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Appointed Role</dt>
                    <dd className="font-medium">
                      {result.appointmentRole
                        ? BAC_APPOINTMENT_ROLE_LABELS[result.appointmentRole] ?? result.appointmentRole
                        : '—'}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-xs text-muted-foreground">Appointment ID</dt>
                    <dd className="font-mono text-xs">{result.matchedAppointmentId || '—'}</dd>
                  </div>
                </dl>
              ) : (
                <p className="mt-2 text-sm text-muted-foreground">
                  {result.reason || 'No active official appointment matched the verification criteria.'}
                </p>
              )}
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  )
}
