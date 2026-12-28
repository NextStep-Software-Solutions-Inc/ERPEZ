import { useState } from 'react'
import { Building2, ShieldCheck, UserCheck, Users } from 'lucide-react'
import { Badge } from '@/components/ui/badge'
import { Card, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { usePermissions } from '@/hooks/usePermissions'
import { PERMISSIONS } from '@/constants/permissions'
import { CommitteesPanel } from '../components/CommitteesPanel'
import { AppointmentsPanel } from '../components/AppointmentsPanel'
import { AppointmentVerificationPanel } from '../components/AppointmentVerificationPanel'

export function BacTwgManagementPage() {
  const { isSuperAdmin, hasPermission } = usePermissions()
  const canManage = isSuperAdmin || hasPermission(PERMISSIONS.Procurement.Bac.Manage)
  const canViewUsers = isSuperAdmin || hasPermission(PERMISSIONS.Admin.Users.Manage)

  const [activeTab, setActiveTab] = useState<'committees' | 'appointments' | 'verification'>(
    'committees',
  )
  const [committeeFilter, setCommitteeFilter] = useState<string>('')

  const handleOpenCommitteeAppointments = (committeeId: string) => {
    setCommitteeFilter(committeeId)
    setActiveTab('appointments')
  }

  return (
    <div className="w-full space-y-6">
      {/* 1. HEADER CARD (aligned with Bidding Evaluation) */}
      <Card className="bg-gradient-to-r from-primary/10 to-primary/5 border-primary/20 shadow-sm overflow-hidden relative">
        <CardHeader className="py-6">
          <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
            <div className="space-y-1.5">
              <CardTitle className="text-2xl sm:text-3xl font-extrabold tracking-tight text-default-900">
                BAC &amp; TWG Management
              </CardTitle>
              <CardDescription className="text-sm sm:text-base text-muted-foreground max-w-3xl">
                Manage agency BAC, Technical Working Group (TWG), and Secretariat committees,
                effective-dated official appointments, ERP user associations, and procurement
                project assignments.
              </CardDescription>
            </div>
            <Badge
              variant="outline"
              className="h-fit w-fit shrink-0 px-3 py-1 font-semibold border-primary/30 text-primary-700 bg-primary/5 shadow-sm"
            >
              <Users className="h-3.5 w-3.5 mr-1.5 text-primary" /> RA 12009 BAC Governance
            </Badge>
          </div>
        </CardHeader>
      </Card>

      {/* 2. WORKSPACE TABS (aligned with Bidding Evaluation) */}
      <Tabs
        value={activeTab}
        onValueChange={(v) =>
          setActiveTab(v as 'committees' | 'appointments' | 'verification')
        }
        className="w-full space-y-4"
      >
        <TabsList className="bg-default-100 p-1.5 rounded-xl border border-default-200 h-auto inline-flex flex-wrap gap-1.5">
          <TabsTrigger
            value="committees"
            className="gap-2 px-5 py-2.5 h-auto rounded-lg font-semibold text-sm data-[state=active]:bg-white data-[state=active]:text-default-900 data-[state=active]:shadow-sm"
          >
            <Building2 className="h-4 w-4 text-primary" />
            <span>Committees</span>
          </TabsTrigger>
          <TabsTrigger
            value="appointments"
            className="gap-2 px-5 py-2.5 h-auto rounded-lg font-semibold text-sm data-[state=active]:bg-white data-[state=active]:text-default-900 data-[state=active]:shadow-sm"
          >
            <UserCheck className="h-4 w-4 text-purple-600" />
            <span>Appointments</span>
          </TabsTrigger>
          <TabsTrigger
            value="verification"
            className="gap-2 px-5 py-2.5 h-auto rounded-lg font-semibold text-sm data-[state=active]:bg-white data-[state=active]:text-default-900 data-[state=active]:shadow-sm"
          >
            <ShieldCheck className="h-4 w-4 text-emerald-600" />
            <span>Verification</span>
          </TabsTrigger>
        </TabsList>

        <TabsContent value="committees" className="space-y-4">
          <CommitteesPanel
            canManage={canManage}
            onSelectCommittee={handleOpenCommitteeAppointments}
          />
        </TabsContent>

        <TabsContent value="appointments" className="space-y-4">
          <AppointmentsPanel
            canManage={canManage}
            canViewUsers={canViewUsers}
            committeeFilter={committeeFilter}
            onCommitteeFilterChange={setCommitteeFilter}
          />
        </TabsContent>

        <TabsContent value="verification" className="space-y-4">
          <AppointmentVerificationPanel />
        </TabsContent>
      </Tabs>
    </div>
  )
}
