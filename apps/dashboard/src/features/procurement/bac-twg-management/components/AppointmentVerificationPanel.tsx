import { useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import {
  AlertCircle,
  CheckCircle2,
  Info,
  RefreshCw,
  ShieldCheck,
  XCircle,
} from 'lucide-react'
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/alert'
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
    <div className="space-y-6">
      <Alert className="border-blue-200 bg-blue-50/70 text-blue-950 shadow-xs">
        <Info className="h-4 w-4 text-blue-600 shrink-0 mt-0.5" />
        <div>
          <AlertTitle className="text-xs font-bold">
            Official Appointment vs. ERP Permissions
          </AlertTitle>
          <AlertDescription className="text-xs mt-0.5 text-blue-900/90">
            Holding ERP application permissions (such as{' '}
            <code className="rounded bg-blue-100/80 px-1 py-0.5 font-mono text-[11px]">
              procurement.bac.manage
            </code>
            ) does <strong>not</strong> constitute proof of an official BAC/TWG appointment.
            Verification checks your linked, active, effective-dated official appointment record and
            does not grant or modify any ERP permissions.
          </AlertDescription>
        </div>
      </Alert>

      <Card className="border border-default-200 shadow-sm bg-white overflow-hidden">
        <CardHeader className="flex flex-col md:flex-row md:items-center justify-between gap-4 pb-4 border-b border-default-100 bg-default-50/50">
          <div>
            <CardTitle className="text-base font-bold text-default-900 flex items-center gap-2">
              <ShieldCheck className="h-5 w-5 text-emerald-600" />
              Verify My Official BAC/TWG Appointment
            </CardTitle>
            <CardDescription className="text-xs text-muted-foreground mt-0.5">
              Check whether your currently signed-in ERP account holds a valid official appointment
              in the active tenant, optionally scoped to a specific procurement project and date.
            </CardDescription>
          </div>
          <Button
            color="primary"
            size="sm"
            onClick={() => verifyMutation.mutate()}
            disabled={verifyMutation.isPending}
            className="h-9 text-xs font-bold gap-1.5 shadow-sm self-start md:self-auto"
          >
            {verifyMutation.isPending ? (
              <RefreshCw className="h-3.5 w-3.5 animate-spin" />
            ) : (
              <ShieldCheck className="h-4 w-4" />
            )}
            {verifyMutation.isPending ? 'Verifying...' : 'Run Verification'}
          </Button>
        </CardHeader>

        <CardContent className="p-6 space-y-6">
          <div className="rounded-lg border border-default-200 bg-default-50/50 p-4 grid gap-4 sm:grid-cols-3">
            <div className="space-y-1.5">
              <Label htmlFor="verify-project" className="text-xs font-semibold text-default-800">
                Procurement Project (Optional)
              </Label>
              <select
                id="verify-project"
                value={procurementProjectId}
                onChange={(e) => setProcurementProjectId(e.target.value)}
                className="flex h-9 w-full rounded-md border border-default-300 bg-white px-3 py-1 text-xs shadow-xs focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-primary/20"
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
              <Label htmlFor="verify-asof" className="text-xs font-semibold text-default-800">
                As-Of Date (Optional)
              </Label>
              <Input
                id="verify-asof"
                type="date"
                value={asOfDate}
                onChange={(e) => setAsOfDate(e.target.value)}
                className="h-9 bg-white text-xs border-default-300"
              />
            </div>

            <div className="flex items-end pb-1">
              <label className="flex items-center gap-2.5 text-xs font-medium text-default-800 cursor-pointer">
                <Switch
                  checked={requireProjectAssignment}
                  onCheckedChange={setRequireProjectAssignment}
                  aria-label="Require explicit project assignment"
                />
                <span>Require project assignment</span>
              </label>
            </div>
          </div>

          {errorMessage && (
            <Alert
              variant="outline"
              color="destructive"
              className="border-destructive/30 bg-destructive/5 text-destructive"
            >
              <AlertCircle className="h-4 w-4" />
              <AlertTitle className="text-xs font-bold">Verification failed</AlertTitle>
              <AlertDescription className="text-xs mt-0.5">{errorMessage}</AlertDescription>
            </Alert>
          )}

          {!result && !errorMessage && (
            <div className="rounded-xl border border-dashed border-default-200 bg-default-50/40 py-10 px-4 text-center space-y-2">
              <ShieldCheck className="h-9 w-9 mx-auto text-default-300" />
              <p className="text-sm font-semibold text-default-700">
                Ready to Verify Official Appointment
              </p>
              <p className="text-xs text-muted-foreground max-w-md mx-auto">
                Click <strong>Run Verification</strong> above to validate your active official
                BAC/TWG appointment record for the current tenant and optional project scope.
              </p>
            </div>
          )}

          {result && categoryMeta && (
            <div
              data-testid="verification-result"
              className={`rounded-lg border border-l-4 p-5 ${
                categoryMeta.tone === 'success'
                  ? 'border-emerald-200 border-l-emerald-500 bg-emerald-50/60'
                  : categoryMeta.tone === 'warning'
                    ? 'border-amber-200 border-l-amber-500 bg-amber-50/60'
                    : 'border-destructive/30 border-l-destructive bg-destructive/5'
              }`}
            >
              <div className="flex flex-wrap items-center gap-2.5">
                {result.isVerified ? (
                  <CheckCircle2 className="h-5 w-5 text-emerald-600 shrink-0" />
                ) : (
                  <XCircle className="h-5 w-5 text-destructive shrink-0" />
                )}
                <span className="text-sm font-bold text-default-900">{categoryMeta.label}</span>
                <Badge
                  variant="outline"
                  className={
                    result.isVerified
                      ? 'border-emerald-300 bg-emerald-100/70 text-emerald-800 text-[10px] font-bold'
                      : 'border-destructive/30 bg-destructive/10 text-destructive text-[10px] font-bold'
                  }
                >
                  {result.isVerified ? 'VERIFIED' : 'NOT VERIFIED'}
                </Badge>
              </div>

              {result.isVerified ? (
                <dl className="mt-4 grid gap-4 rounded-md border border-emerald-200/70 bg-white/80 p-4 text-xs sm:grid-cols-3">
                  <div>
                    <dt className="text-[10px] font-semibold uppercase tracking-wider text-muted-foreground">
                      Official Name
                    </dt>
                    <dd className="mt-0.5 font-bold text-default-900">
                      {result.officialName || '—'}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-[10px] font-semibold uppercase tracking-wider text-muted-foreground">
                      Appointed Role
                    </dt>
                    <dd className="mt-0.5 font-bold text-default-900">
                      {result.appointmentRole
                        ? BAC_APPOINTMENT_ROLE_LABELS[result.appointmentRole] ??
                          result.appointmentRole
                        : '—'}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-[10px] font-semibold uppercase tracking-wider text-muted-foreground">
                      Appointment ID
                    </dt>
                    <dd className="mt-0.5 font-mono text-[11px] text-default-700 break-all">
                      {result.matchedAppointmentId || '—'}
                    </dd>
                  </div>
                </dl>
              ) : (
                <p className="mt-2.5 text-xs text-default-700">
                  {result.reason ||
                    'No active official appointment matched the verification criteria.'}
                </p>
              )}
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  )
}
