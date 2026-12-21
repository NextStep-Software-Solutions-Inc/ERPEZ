/**
 * APR List Page Component
 * Main page for viewing and managing APRs with live backend API data
 */

import { useEffect, useMemo, useState, useCallback } from 'react'
import { useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { useAtom } from 'jotai'
import {
  createAPRDialogOpenAtom,
  aprListFilterAtom,
} from '@/features/procurement/apr/atoms'
import { useAPRs, useDeleteAPRMutation } from '@/features/procurement/apr/handlers/hooks'
import { invalidateAPRQueries } from '@/features/procurement/apr/utils/invalidateAPRQueries'
import { getAPRsTableColumns } from '@/features/procurement/apr/tables/APRsTableColumns'
import { APRsTableToolbar } from '@/features/procurement/apr/tables/APRsTableToolbar'
import { CreateAPRDialog, AddAgencyAPPDialog } from '@/features/procurement/apr/dialogs'
import type { APRListItemDto } from '@/features/procurement/apr/types'
import { TemplateTable } from '@/components/TemplateTable'
import { Card, CardContent, CardHeader, CardTitle, CardDescription } from '@/components/ui/card'
import { Badge } from '@/components/ui/badge'
import { AlertCircle, ClipboardList, Loader2 } from 'lucide-react'
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog'

export function APRListPage() {
  const navigate = useNavigate()
  const [, setCreateAPRDialogOpen] = useAtom(createAPRDialogOpenAtom)
  const [filter, setFilter] = useAtom(aprListFilterAtom)
  const [aprToDelete, setAprToDelete] = useState<APRListItemDto | null>(null)
  const [pagination, setPagination] = useState({ pageIndex: 0, pageSize: 10 })

  const searchTerm = filter.searchTerm
  const statusFilter = filter.status
  const fiscalYearFilter = filter.fiscalYear

  const sieveFilters = useMemo(() => {
    const parts: string[] = []
    if (searchTerm.trim()) {
      parts.push(`APRNumber@=${searchTerm.trim()}`)
    }
    if (statusFilter && statusFilter !== 'all') {
      parts.push(`Status==${statusFilter}`)
    }
    return parts.length > 0 ? parts.join(',') : undefined
  }, [searchTerm, statusFilter])

  useEffect(() => {
    setPagination((prev) => ({ ...prev, pageIndex: 0 }))
  }, [sieveFilters])

  // Fetch APRs from real backend database with server-side Sieve pagination
  const { data: responseData, isLoading, error, refetch } = useAPRs({
    queryParams: {
      PageNumber: pagination.pageIndex + 1,
      PageSize: pagination.pageSize,
      Filters: sieveFilters,
    },
  } as any)

  const { mutateAsync: deleteAPR, isPending: isDeleting } = useDeleteAPRMutation()

  // Extract items array and pagination metadata from PaginatedApiResponse
  const aprList: APRListItemDto[] = useMemo(() => {
    if (!responseData) return []
    if (Array.isArray(responseData)) return responseData
    if (Array.isArray((responseData as any).data)) return (responseData as any).data
    if (Array.isArray((responseData as any).items)) return (responseData as any).items
    return []
  }, [responseData])

  const totalCount: number = responseData?.totalRows ?? aprList.length
  const totalPages: number = responseData?.totalPageNumber ?? Math.max(1, Math.ceil(totalCount / pagination.pageSize))

  /**
   * Apply residual client-side fiscal year filter (FiscalYear is a nested relation)
   */
  const filteredAprList = useMemo(() => {
    if (!fiscalYearFilter) return aprList
    return aprList.filter((apr) => {
      if (apr.fiscalYear && Number(apr.fiscalYear) !== Number(fiscalYearFilter)) {
        return false
      }
      return true
    })
  }, [aprList, fiscalYearFilter])

  const handleCreateClick = () => {
    setCreateAPRDialogOpen(true)
  }

  const handleViewAPR = useCallback((apr: any) => {
    navigate({
      to: '/v2/agency-purchase-requests-apr/$aprId',
      params: { aprId: apr.id },
    })
  }, [navigate])

  const handleDeleteClick = useCallback((apr: APRListItemDto) => {
    setAprToDelete(apr)
  }, [])

  const queryClient = useQueryClient()

  const handleConfirmDelete = async () => {
    if (!aprToDelete) return
    try {
      await deleteAPR({
        pathParams: { aprId: aprToDelete.id },
      } as any)
      invalidateAPRQueries(queryClient)
      setAprToDelete(null)
      refetch()
    } catch {
      // Global API interceptor displays the error toast
    }
  }

  const columns = useMemo(
    () =>
      getAPRsTableColumns({
        onView: handleViewAPR,
        onDelete: handleDeleteClick,
      }),
    [handleViewAPR, handleDeleteClick]
  )

  return (
    <div className="w-full space-y-6 pb-10">
      {/* Header Card */}
      <Card className="bg-gradient-to-r from-primary/10 to-primary/5 border-primary/20">
        <CardHeader>
          <div className="flex items-center justify-between gap-4 flex-wrap">
            <div className="space-y-1">
              <CardTitle className="text-3xl">Agency Purchase Requests (APR)</CardTitle>
              <CardDescription className="text-base">
                Manage all APRs and track procurement requests to PS-DBM
              </CardDescription>
            </div>
            <div className="flex items-center gap-2">
              <Badge variant="outline" className="h-fit px-3 py-1 font-semibold">
                <ClipboardList className="h-3.5 w-3.5 mr-1.5" /> APR
              </Badge>
            </div>
          </div>
        </CardHeader>
      </Card>

      <div className="space-y-4 bg-gray-50 rounded-lg p-4">
        {/* Toolbar */}
        {<APRsTableToolbar
          searchTerm={searchTerm}
          onSearchChange={(term: string) =>
            setFilter((prev) => ({ ...prev, searchTerm: term }))
          }
          status={statusFilter}
          onStatusChange={(status: string) =>
            setFilter((prev) => ({ ...prev, status }))
          }
          fiscalYear={fiscalYearFilter}
          onFiscalYearChange={(year: number) =>
            setFilter((prev) => ({ ...prev, fiscalYear: year }))
          }
          onCreateClick={handleCreateClick}
        /> as any}

        {/* Error State */}
        {error && (
          <Card className="border-red-200 bg-red-50">
            <CardContent className="pt-6 flex items-center justify-between gap-2 text-red-800">
              <div className="flex items-center gap-2">
                <AlertCircle className="h-5 w-5 flex-shrink-0 text-red-600" />
                <div>
                  <p className="font-medium">Failed to load APRs</p>
                  <p className="text-sm">{String((error as any)?.message || 'An error occurred while fetching APRs from server')}</p>
                </div>
              </div>
              <button
                onClick={() => refetch()}
                className="px-3 py-1 bg-red-100 hover:bg-red-200 text-red-800 text-sm font-medium rounded border border-red-300"
              >
                Retry
              </button>
            </CardContent>
          </Card>
        )}

        {/* Loading State */}
        {isLoading && (
          <Card>
            <CardContent className="pt-6">
              <div className="flex items-center justify-center gap-2 text-gray-500 py-12">
                <Loader2 className="h-6 w-6 animate-spin text-primary" />
                <span className="text-sm font-medium">Fetching live APRs from database...</span>
              </div>
            </CardContent>
          </Card>
        )}

        {/* Live Table */}
        {!isLoading && filteredAprList && filteredAprList.length > 0 && (
          <Card>
            <CardContent className="pt-6">
              <TemplateTable
                columns={columns as any}
                data={filteredAprList}
                actions={['read', 'write', 'delete', 'submit']}
                manualPagination={true}
                pageCount={totalPages}
                pageIndex={pagination.pageIndex}
                pageSize={pagination.pageSize}
                totalCount={totalCount}
                onPaginationChange={setPagination}
              />
            </CardContent>
          </Card>
        )}

        {/* Empty State */}
        {!isLoading && (!filteredAprList || filteredAprList.length === 0) && !error && (
          <Card>
            <CardContent className="pt-6">
              <div className="text-center py-12">
                <ClipboardList className="mx-auto h-12 w-12 text-gray-400 mb-3" />
                <p className="text-gray-600 font-medium mb-1">
                  {searchTerm.trim() || statusFilter !== 'all'
                    ? 'No APRs match your filters'
                    : 'No Agency Purchase Requests found'}
                </p>
                <p className="text-sm text-gray-400">
                  {searchTerm.trim() || statusFilter !== 'all'
                    ? 'Try adjusting your search criteria'
                    : 'Create your first APR from an approved Annual Procurement Plan (APP)'}
                </p>
              </div>
            </CardContent>
          </Card>
        )}
      </div>

      {/* Delete Confirmation Dialog */}
      <AlertDialog open={!!aprToDelete} onOpenChange={(open) => !open && setAprToDelete(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete Draft APR?</AlertDialogTitle>
            <AlertDialogDescription>
              Are you sure you want to delete <span className="font-semibold">{aprToDelete?.aprNumber}</span>? This action cannot be undone.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={isDeleting}>Cancel</AlertDialogCancel>
            <AlertDialogAction
              onClick={handleConfirmDelete}
              disabled={isDeleting}
              className="bg-red-600 hover:bg-red-700 text-white"
            >
              {isDeleting ? 'Deleting...' : 'Delete'}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      {/* Dialogs */}
      <CreateAPRDialog />
      <AddAgencyAPPDialog />
    </div>
  )
}

export default APRListPage
