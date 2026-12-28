import { useState } from 'react'
import { Building2, ShieldCheck, UserCheck } from 'lucide-react'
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
    <div className="space-y-6 p-4 sm:p-6">
      <div className="space-y-1">
        <h1 className="text-2xl font-semibold tracking-tight text-foreground">
          BAC &amp; TWG Management
        </h1>
        <p className="text-sm text-muted-foreground">
          Manage agency BAC, Technical Working Group (TWG), and Secretariat committees, effective-dated
          official appointments, ERP user associations, and procurement project assignments.
        </p>
      </div>

      <Tabs
        value={activeTab}
        onValueChange={(v) =>
          setActiveTab(v as 'committees' | 'appointments' | 'verification')
        }
        className="space-y-4"
      >
        <TabsList className="grid w-full max-w-xl grid-cols-3">
          <TabsTrigger value="committees" className="gap-1.5">
            <Building2 className="h-4 w-4" />
            <span>Committees</span>
          </TabsTrigger>
          <TabsTrigger value="appointments" className="gap-1.5">
            <UserCheck className="h-4 w-4" />
            <span>Appointments</span>
          </TabsTrigger>
          <TabsTrigger value="verification" className="gap-1.5">
            <ShieldCheck className="h-4 w-4" />
            <span>Verification</span>
          </TabsTrigger>
        </TabsList>

        <TabsContent value="committees">
          <CommitteesPanel
            canManage={canManage}
            onSelectCommittee={handleOpenCommitteeAppointments}
          />
        </TabsContent>

        <TabsContent value="appointments">
          <AppointmentsPanel
            canManage={canManage}
            canViewUsers={canViewUsers}
            committeeFilter={committeeFilter}
            onCommitteeFilterChange={setCommitteeFilter}
          />
        </TabsContent>

        <TabsContent value="verification">
          <AppointmentVerificationPanel />
        </TabsContent>
      </Tabs>
    </div>
  )
}
