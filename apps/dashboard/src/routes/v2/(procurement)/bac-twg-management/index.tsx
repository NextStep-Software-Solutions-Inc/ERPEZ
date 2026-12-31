import { createFileRoute } from '@tanstack/react-router'
import { RoutePermissionGuard } from '@/components/RoutePermissionGuard'
import { PERMISSIONS } from '@/constants/permissions'
import { BacTwgManagementPage } from '@/features/procurement/bac-twg-management/pages/BacTwgManagementPage'

export const Route = createFileRoute('/v2/(procurement)/bac-twg-management/')({
  component: BacTwgManagementRoute,
})

function BacTwgManagementRoute() {
  return (
    <RoutePermissionGuard
      permission={PERMISSIONS.Procurement.Bac.Manage}
      message="You do not have permission to access BAC & TWG Management."
    >
      <BacTwgManagementPage />
    </RoutePermissionGuard>
  )
}
