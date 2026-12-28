import { useEffect, useState } from 'react'
import { Link } from '@tanstack/react-router'
import {
  FileText,
  ScrollText,
  ShieldCheck,
  Send,
  Printer,
  Sparkles,
  Layers,
  FilePlus,
  Loader2,
  Trash2,
  Calendar,
  History,
  Link as LinkIcon,
  CheckCircle2,
  Edit,
  Download,
  RotateCcw,
  Clock,
  CalendarRange,
  AlertTriangle,
  Eye,
  Lock,
} from 'lucide-react'
import { ConsolidatedPrItemDetailsModal, type ConsolidatedPrItemDetails } from '../dialogs/ConsolidatedPrItemDetailsModal'
import { toast } from 'sonner'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { Button } from '@/components/ui/button'
import { BacResolutionStatusBadge, BiddingScheduleGanttStrip } from './index'
import type {
  BacResolutionRole,
  BacResolutionWhereasClause,
  BacResolutionLogEntry,
  BacProjectDetails,
  ReturnBacResolutionPayload,
} from '../types'
import {
  createQueryHookFromTemplate,
  createMutationHookFromTemplate,
} from 'erpez-shared-lib'
import { getBacResolutionRequest } from '../handlers/getBacResolutionRequest'
import { generateBACResolutionDocumentRequest } from '../handlers/generateBacResolutionDocumentRequest'
import { downloadBacResolutionDocumentRequest } from '../handlers/downloadBacResolutionDocumentRequest'
import { ApproveBacResolutionDialog } from '../dialogs/ApproveBacResolutionDialog'
import { ReturnBacResolutionDialog } from '../dialogs/ReturnBacResolutionDialog'
import type { ApproveBacResolutionFormValues } from '../forms/ApproveBacResolutionForm'
import {
  isBacProjectReadyForScheduling,
  isBacProjectPublicBidding,
} from '../utils/bacResolutionWorkflow'
import {
  useApproveSpecificBacResolution,
  useBacResolutionSignatoriesPreview,
  useReturnBacResolution,
} from '../handlers'
import { BacResolutionSignatoriesCard } from './BacResolutionSignatoriesCard'
import {
  canApproveBacResolution,
  extractApiErrorMessage,
  isBacCommitteeEditableStatus,
} from '../hooks/useActiveBacCommittees'
import { Badge } from '@/components/ui/badge'

const useBacResolution = createQueryHookFromTemplate(getBacResolutionRequest)
const useGenerateBACResolutionDocument = createMutationHookFromTemplate(
  generateBACResolutionDocumentRequest,
)
const useDownloadBacResolutionDocument = createMutationHookFromTemplate(
  downloadBacResolutionDocumentRequest,
)

interface DetailsPanelProps {
  selectedId: string | null
  role: BacResolutionRole
  isLoading?: boolean
  onEdit?: (project?: BacProjectDetails) => void
  onLinkPrs?: () => void
  onPrint?: () => void | Promise<void>
  onSubmit?: () => void | Promise<void>
  onViewDocument?: () => void
  onCreatePr?: () => void
  onDelete?: () => void
  onGenerateDocument?: () => void | Promise<void>
}

export function DetailsPanel({
  selectedId,
  role,
  isLoading = false,
  onEdit,
  onLinkPrs: _onLinkPrs,
  onPrint,
  onSubmit,
  onCreatePr,
  onDelete,
}: DetailsPanelProps) {
  const [activeTab, setActiveTab] = useState('overview')
  const [approveOpen, setApproveOpen] = useState(false)
  const [returnOpen, setReturnOpen] = useState(false)
  const [selectedResolutionId, setSelectedResolutionId] = useState<string | null>(null)
  const [selectedCprItem, setSelectedCprItem] = useState<ConsolidatedPrItemDetails | null>(null)
  const [isCprModalOpen, setIsCprModalOpen] = useState(false)

  const { mutateAsync: approveSpecificBacResolution, isPending: isApproving } =
    useApproveSpecificBacResolution()
  const { mutateAsync: returnBacResolution, isPending: isReturning } =
    useReturnBacResolution()

  const {
    mutateAsync: generateBACResolutionDocument,
    isPending: isGenerating,
  } = useGenerateBACResolutionDocument()
  const {
    mutateAsync: downloadBacResolutionDocument,
    isPending: isDownloading,
  } = useDownloadBacResolutionDocument()

  const { data: responseData, isPending: isFetching } = useBacResolution({
    pathParams: { id: selectedId || '' },
    queryParams: {},
    enabled: !!selectedId,
  })

  const projectResolutions = responseData?.data?.bacResolutions ?? []
  const defaultResolution =
    projectResolutions.find(
      (r) =>
        (r.status || '').toLowerCase() === 'submitted' &&
        !r.signatoriesLockedAtUtc,
    ) ?? projectResolutions[0]

  useEffect(() => {
    setSelectedResolutionId(defaultResolution?.id ?? null)
  }, [selectedId, defaultResolution?.id])

  const activeResolution =
    projectResolutions.find((r) => r.id === selectedResolutionId) ??
    defaultResolution

  const { data: signatoriesPreviewResponse } = useBacResolutionSignatoriesPreview({
    pathParams: { resolutionId: activeResolution?.id || '' },
    queryParams: {},
    enabled: Boolean(activeResolution?.id),
  })
  const signatoriesPreview = signatoriesPreviewResponse?.data ?? null

  const handleApprove = async ({ remarks }: ApproveBacResolutionFormValues) => {
    const targetResolutionId = activeResolution?.id
    if (!targetResolutionId) {
      toast.error('No BAC Resolution record found to approve.')
      return
    }

    try {
      await toast.promise(
        approveSpecificBacResolution({
          pathParams: { resolutionId: targetResolutionId },
          payload: { remarks },
        }),
        {
          loading: 'Approving BAC Resolution and locking signatory snapshot...',
          success: 'BAC Resolution approved and signatory snapshot locked!',
          error: (err) =>
            extractApiErrorMessage(err, 'Failed to approve BAC Resolution.'),
        },
      )
      setApproveOpen(false)
    } catch {
      // handled by toast
    }
  }

  const handleReturn = async (values: ReturnBacResolutionPayload) => {
    try {
      await toast.promise(
        returnBacResolution({
          payload: values,
          pathParams: { id: selectedId || '' },
          queryParams: { id: selectedId || '' },
        }),
        {
          loading: 'Returning BAC Resolution...',
          success: 'BAC Resolution returned for revision.',
          error: (err) =>
            err instanceof Error
              ? err.message
              : 'Failed to return BAC Resolution.',
        },
      )
      setReturnOpen(false)
    } catch {
      // handled by toast
    }
  }

  if (!selectedId) {
    return (
      <Card className="border border-dashed border-default-200 bg-default-50/50 shadow-sm h-full">
        <CardContent className="flex min-h-[500px] items-center justify-center p-8 text-center">
          <div className="max-w-md space-y-3">
            <div className="flex h-12 w-12 items-center justify-center rounded-2xl bg-primary/10 text-primary mx-auto">
              <ScrollText className="h-6 w-6" />
            </div>
            <p className="text-lg font-bold text-foreground">
              No BAC Resolution Selected
            </p>
            <p className="text-xs text-muted-foreground leading-relaxed">
              Select a BAC resolution from the queue on the left to view its
              complete specifications, WHEREAS clauses, signatories, linked PRs,
              and audit trail.
            </p>
          </div>
        </CardContent>
      </Card>
    )
  }

  if (isFetching) {
    return (
      <Card className="border border-default-200 shadow-sm h-full">
        <CardContent className="flex min-h-[500px] items-center justify-center p-8 text-center">
          <div className="space-y-2">
            <Loader2 className="h-6 w-6 animate-spin text-primary mx-auto" />
            <p className="text-xs text-muted-foreground">
              Loading BAC Project details...
            </p>
          </div>
        </CardContent>
      </Card>
    )
  }

  const resolution = responseData?.data

  const handleGenerateDocument = async () => {
    const bacResolutionId = activeResolution?.id ?? resolution?.bacResolutions?.[0]?.id
    if (!bacResolutionId) {
      toast.error('No BAC Resolution found for this project')
      return
    }

    const exportPromise = (async () => {
      const genResponse = await generateBACResolutionDocument({
        pathParams: { id: bacResolutionId },
        queryParams: { format: 'Pdf' },
      })

      const documentId = genResponse.data
      if (!documentId) {
        throw new Error('No document ID returned from generation service')
      }

      const downloadResponse = await downloadBacResolutionDocument({
        pathParams: { documentId },
      })

      const blob = downloadResponse.blob
      const resNum =
        activeResolution?.resolutionNumber ??
        resolution?.bacResolutions?.[0]?.resolutionNumber
      const filename = resNum
        ? `BAC_Resolution_${resNum}.pdf`
        : `BAC_Resolution_${bacResolutionId}.pdf`

      const link = document.createElement('a')
      link.href = URL.createObjectURL(blob)
      link.download = filename
      document.body.appendChild(link)
      link.click()
      document.body.removeChild(link)
      URL.revokeObjectURL(link.href)
    })()

    toast.promise(exportPromise, {
      loading: 'Generating and downloading BAC Resolution document...',
      success: 'BAC Resolution PDF downloaded successfully!',
      error: (err) =>
        err instanceof Error
          ? err.message
          : 'Failed to export BAC Resolution document.',
    })
  }

  const selectedProject = responseData?.data

  if (!selectedProject) {
    return (
      <Card className="border border-dashed border-default-200 bg-default-50/50 shadow-sm h-full">
        <CardContent className="flex min-h-[500px] items-center justify-center p-8 text-center">
          <p className="text-xs text-muted-foreground">
            Project details not found.
          </p>
        </CardContent>
      </Card>
    )
  }

  // Real Data Extraction & Mapping from Backend Response
  const sourceType =
    selectedProject.sourceType ||
    (selectedProject.appItem ? 'APPItem' : 'ConsolidatedPR')
  const isAppItemSource = sourceType === 'APPItem'

  const consolidatedPR = selectedProject.consolidatedPR as
    | {
        cprNumber?: string
        prNumber?: string
        description?: string
        modeOfProcurementName?: string
        modeOfProcurement?: string
        items?: ConsolidatedPrItemDetails[]
      }
    | undefined
  const cprItems = consolidatedPR?.items || []
  const cprNumber = consolidatedPR?.cprNumber || consolidatedPR?.prNumber
  const cprDescription = consolidatedPR?.description
  const cprProcurementMode =
    consolidatedPR?.modeOfProcurementName || consolidatedPR?.modeOfProcurement

  const title =
    selectedProject.title ||
    selectedProject.appItem?.ppmpItemName ||
    cprDescription

  const status = selectedProject.status
  const resolutionNumber = selectedProject.resolutionNumber
  const abc = selectedProject.abc

  const statusLower = (selectedProject.status || 'draft').toLowerCase()
  const isDraft = statusLower === 'draft'
  const hasApprovalAttachment = Boolean(selectedProject.approvalAttachmentFileId)
  const isResolutionApproved =
    selectedProject.bacResolutions?.some(
      (r) => (r.status || '').toLowerCase() === 'approved',
    ) ?? false
  const isApproved =
    statusLower === 'approved' ||
    statusLower === 'approve' ||
    statusLower === 'posted' ||
    hasApprovalAttachment ||
    isResolutionApproved
  const isReturned = statusLower === 'returned' || statusLower === 'decline'
  const isForApproval =
    statusLower === 'for-approval' ||
    statusLower === 'submitted' ||
    statusLower === 'submit'
  const isEditable = isBacCommitteeEditableStatus(
    selectedProject.status,
    activeResolution?.signatoriesLockedAtUtc,
  )
  const canApproveActiveResolution = canApproveBacResolution(activeResolution)

  const officeName = selectedProject.appItem?.Office?.name

  const procurementMode =
    selectedProject.appItem?.ProcurementMode?.name || cprProcurementMode
  const fundSource = selectedProject.appItem?.FundSource?.name
  // 'General Fund'

  const endUserRep = selectedProject.endUserRepresentative
    ? `${selectedProject.endUserRepresentative.firstName} ${selectedProject.endUserRepresentative.lastName}`
    : selectedProject.appItem?.Office?.name || officeName

  const techRep = selectedProject.techRepresentative
    ? `${selectedProject.techRepresentative.firstName} ${selectedProject.techRepresentative.lastName}`
    : null

  const resolutionType = selectedProject.resolutionType
  const dateResolved = selectedProject.dateResolved
  const resolvedLocation = selectedProject.resolvedLocation
  const createdBy = selectedProject.createdBy
  const createdAt = selectedProject.createdAt
  const approvedBy = selectedProject.approvedBy
  const approvedAt = selectedProject.approvedAt

  const appItemLinks = selectedProject.appItemLinks || []

  const allClauseLinks = selectedProject.bacResolutions?.[0]?.clauseLinks || []
  const whereasClauseLinks = allClauseLinks
    .filter((c) => (c.clauseType || 'Whereas').toLowerCase() === 'whereas')
    .map((c) => ({ id: c.id, name: c.name || 'WHEREAS Clause', body: c.body }))

  const nowThereforeClauseLinks = allClauseLinks
    .filter((c) => (c.clauseType || '').toLowerCase() === 'nowtherefore')
    .map((c) => ({
      id: c.id,
      name: c.name || 'NOW, THEREFORE Clause',
      body: c.body,
    }))

  const resolvedClauseLinks = allClauseLinks
    .filter((c) => (c.clauseType || '').toLowerCase() === 'resolved')
    .map((c) => ({ id: c.id, name: c.name || 'RESOLVED Clause', body: c.body }))

  const legacyWhereasClauses: BacResolutionWhereasClause[] =
    selectedProject.bacResolutions?.flatMap((item) =>
      Array.isArray(item.whereasClauses)
        ? item.whereasClauses.map((clause) => ({
            id: clause.id,
            name: clause.name || 'Whereas Clause',
            body: clause.body || '',
          }))
        : [],
    ) || []

  const activeWhereasList =
    whereasClauseLinks.length > 0 ? whereasClauseLinks : legacyWhereasClauses

  const activityLog: BacResolutionLogEntry[] = (
    selectedProject.approvalEvents || []
  ).map((e) => ({
    id: e.id,
    action:
      e.action === 'Approved'
        ? 'BAC Resolution Approved'
        : e.action === 'Returned'
          ? 'BAC Resolution Returned'
          : e.action,
    actor: e.actorName
      ? `${e.actorName}${e.role ? ` (${e.role})` : ''}`
      : e.role || 'System',
    timestamp: new Date(e.timestamp).toLocaleString('en-US', {
      year: 'numeric',
      month: 'short',
      day: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
    }),
    note:
      e.remarks ||
      (e.attachmentFileId ? 'Signed resolution document attached' : null),
  }))

  const isReadyForScheduling = isBacProjectReadyForScheduling(selectedProject)
  const isPublicBidding = isBacProjectPublicBidding(selectedProject)
  const hasConsolidatedPr = Boolean(
    cprNumber ||
      selectedProject.consolidatedPR ||
      selectedProject.consolidatedPRId,
  )
  const showSchedulingWarning = isPublicBidding && !hasConsolidatedPr

  return (
    <div className="space-y-4">
      {/* Sticky Top Header Banner */}
      <Card className="border border-default-200 shadow-sm bg-linear-to-r from-default-50 to-white">
        <CardHeader className="space-y-3 pb-4">
          <div className="flex flex-wrap items-start justify-between gap-3">
            <div className="space-y-1.5 min-w-0 flex-1">
              <div className="flex items-center gap-2 flex-wrap">
                <span className="font-bold text-base text-primary flex items-center gap-1.5">
                  <FileText className="h-4 w-4" />
                  {resolutionNumber}
                </span>
                <BacResolutionStatusBadge status={status} />
                {isReadyForScheduling && selectedId && (
                  <Link
                    to="/v2/bac-resolutions/$resolutionId/bidding-schedule"
                    params={{ resolutionId: selectedId }}
                    className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded-full text-xs font-medium border border-teal-400 text-teal-700 bg-teal-50 hover:bg-teal-100 hover:border-teal-500 transition-colors shadow-2xs"
                  >
                    <CalendarRange className="h-3 w-3 text-teal-600" />
                    Ready for Scheduling
                  </Link>
                )}
              </div>
              <h2 className="text-lg font-bold text-foreground line-clamp-2">
                {title}
              </h2>
            </div>

            {/* Quick Actions in Header Banner */}
            <div className="flex flex-wrap items-center gap-2">
              {selectedId && isReadyForScheduling && (
                <Button
                  asChild
                  size="sm"
                  variant="default"
                  className="gap-1.5 text-xs bg-primary hover:bg-primary/90 text-white shadow-xs"
                >
                  <Link
                    to="/v2/bac-resolutions/$resolutionId/bidding-schedule"
                    params={{ resolutionId: selectedId }}
                  >
                    <Calendar className="h-3.5 w-3.5" />
                    Bidding Schedule
                  </Link>
                </Button>
              )}

              {onEdit && isEditable && (
                <Button
                  size="sm"
                  variant="outline"
                  onClick={() => onEdit(selectedProject)}
                  disabled={isLoading}
                  className="gap-1.5 text-xs border-amber-300 text-amber-700 hover:bg-amber-50 dark:border-amber-700 dark:text-amber-400 dark:hover:bg-amber-950/50"
                >
                  <Edit className="h-3.5 w-3.5" />
                  Edit
                </Button>
              )}
              {isApproved && onCreatePr && (
                <Button
                  size="sm"
                  onClick={onCreatePr}
                  disabled={isLoading}
                  className="gap-1.5 text-xs bg-emerald-600 hover:bg-emerald-700 text-white shadow-xs"
                >
                  <FilePlus className="h-3.5 w-3.5" />
                  Create PR
                </Button>
              )}

              {onPrint && (
                <Button
                  size="sm"
                  variant="outline"
                  onClick={onPrint}
                  disabled={isLoading}
                  className="gap-1.5 text-xs border-purple-300 text-purple-600 hover:bg-purple-50"
                >
                  <Printer className="h-3.5 w-3.5 text-purple-600" />
                  Print PDF
                </Button>
              )}

              {selectedId && (
                <Button
                  size="sm"
                  variant="outline"
                  onClick={handleGenerateDocument}
                  disabled={isLoading || isGenerating || isDownloading}
                  className="gap-1.5 text-xs border-emerald-300 text-emerald-700 hover:bg-emerald-50 font-medium"
                >
                  {isGenerating || isDownloading ? (
                    <Loader2 className="h-3.5 w-3.5 animate-spin text-emerald-700" />
                  ) : (
                    <Download className="h-3.5 w-3.5 text-emerald-700" />
                  )}
                  Generate BAC Resolution (PDF)
                </Button>
              )}

              {(role === 'procurement-staff' || role === 'all') &&
                (isDraft || isReturned) &&
                onSubmit && (
                  <Button
                    size="sm"
                    onClick={onSubmit}
                    disabled={isLoading}
                    className="gap-1.5 text-xs bg-primary hover:bg-primary/90 text-white shadow-xs"
                  >
                    <Send className="h-3.5 w-3.5" />
                    Submit for Approval
                  </Button>
                )}

              {(role === 'bac-chairperson' || role === 'all') &&
                canApproveActiveResolution && (
                  <Button
                    size="sm"
                    onClick={() => setApproveOpen(true)}
                    disabled={isLoading || isApproving || isReturning}
                    className="gap-1.5 text-xs bg-emerald-600 hover:bg-emerald-700 text-white shadow-xs"
                  >
                    <ShieldCheck className="h-3.5 w-3.5" />
                    Approve
                  </Button>
                )}

              {(role === 'bac-chairperson' || role === 'all') &&
                isForApproval && (
                  <Button
                    size="sm"
                    variant="outline"
                    onClick={() => setReturnOpen(true)}
                    disabled={isLoading || isApproving || isReturning}
                    className="gap-1.5 text-xs border-amber-300 text-amber-700 hover:bg-amber-50"
                  >
                    <RotateCcw className="h-3.5 w-3.5" />
                    Return
                  </Button>
                )}

              {onDelete && (
                <Button
                  size="sm"
                  variant="outline"
                  onClick={onDelete}
                  disabled={isLoading}
                  className="gap-1.5 text-xs text-destructive border-destructive/30 hover:bg-destructive/10 hover:border-destructive/50"
                >
                  <Trash2 className="h-3.5 w-3.5" />
                  Delete
                </Button>
              )}
            </div>
          </div>

          {/* Quick Metrics Strip */}
          <div className="grid grid-cols-2 md:grid-cols-4 gap-3 pt-3 border-t border-default-100 text-xs">
            <div>
              <span className="text-muted-foreground block text-[10px] uppercase font-semibold">
                APPROVED BUDGET (ABC)
              </span>
              <span className="font-bold text-emerald-700 text-sm">
                ₱{abc.toLocaleString('en-US', { minimumFractionDigits: 2 })}
              </span>
            </div>

            <div>
              <span className="text-muted-foreground block text-[10px] uppercase font-semibold">
                {isAppItemSource ? 'IMPLEMENTING UNIT' : 'CPR NUMBER'}
              </span>
              <span className="font-medium text-foreground truncate block">
                {isAppItemSource ? officeName || '—' : cprNumber || '—'}
              </span>
            </div>

            <div>
              <span className="text-muted-foreground block text-[10px] uppercase font-semibold">
                PROCUREMENT MODE
              </span>
              <span className="font-semibold text-purple-600 truncate block">
                {procurementMode || '—'}
              </span>
            </div>

            <div>
              <span className="text-muted-foreground block text-[10px] uppercase font-semibold">
                SOURCE OF FUND
              </span>
              <span className="font-medium text-foreground truncate block">
                {isAppItemSource ? fundSource || '—' : 'N/A'}
              </span>
            </div>
          </div>
        </CardHeader>
      </Card>

      {/* Amber Alert Banner */}
      {showSchedulingWarning && (
        <div className="rounded-xl border border-amber-200 bg-amber-50/80 p-3.5 flex items-center gap-3 text-xs text-amber-900 shadow-2xs">
          <AlertTriangle className="h-4 w-4 text-amber-600 shrink-0" />
          <span className="font-medium">
            Link exactly one Consolidated PR to keep this BAC Resolution in the
            Competitive Bidding scheduling flow.
          </span>
        </div>
      )}

      {/* Structured Tabs Bar */}
      <Tabs
        value={activeTab}
        onValueChange={setActiveTab}
        className="space-y-4"
      >
        <TabsList
          className={
            isAppItemSource
              ? 'grid grid-cols-2 md:grid-cols-4 w-full bg-default-100/80 p-1 rounded-xl h-auto'
              : 'grid grid-cols-2 md:grid-cols-5 w-full bg-default-100/80 p-1 rounded-xl h-auto'
          }
        >
          <TabsTrigger value="overview" className="gap-1.5 text-xs py-2">
            <Sparkles className="h-3.5 w-3.5" />
            Overview & Actions
          </TabsTrigger>
          <TabsTrigger value="source" className="gap-1.5 text-xs py-2">
            <Layers className="h-3.5 w-3.5" />
            Procurement Source
          </TabsTrigger>
          <TabsTrigger value="clauses" className="gap-1.5 text-xs py-2">
            <FileText className="h-3.5 w-3.5" />
            WHEREAS Clauses
          </TabsTrigger>
          {!isAppItemSource && (
            <TabsTrigger value="linked" className="gap-1.5 text-xs py-2">
              <Calendar className="h-3.5 w-3.5" />
              Linked PRs & Sched
            </TabsTrigger>
          )}
          <TabsTrigger value="audit" className="gap-1.5 text-xs py-2">
            <History className="h-3.5 w-3.5" />
            Audit Trail
          </TabsTrigger>
        </TabsList>

        {/* TAB 1: OVERVIEW & ACTIONS */}
        <TabsContent value="overview" className="space-y-4">
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            {/* Resolution Metadata Card */}
            <Card className="border border-default-200 shadow-sm">
              <CardHeader className="pb-3">
                <CardTitle className="text-sm font-semibold flex items-center gap-2">
                  <FileText className="h-4 w-4 text-primary" />
                  Resolution Metadata
                </CardTitle>
              </CardHeader>
              <CardContent className="space-y-3 text-xs">
                <div className="grid grid-cols-2 gap-3 pb-2 border-b border-default-100">
                  <div>
                    <span className="text-muted-foreground block text-[11px]">
                      Resolution Number
                    </span>
                    <span className="font-bold text-foreground">
                      {resolutionNumber}
                    </span>
                  </div>
                  <div>
                    <span className="text-muted-foreground block text-[11px]">
                      Resolution Type
                    </span>
                    <Badge className="bg-purple-600 hover:bg-purple-700 text-white text-[10px] rounded-full px-2.5">
                      {resolutionType}
                    </Badge>
                  </div>
                </div>

                <div className="space-y-1">
                  <span className="text-muted-foreground block text-[11px]">
                    Resolved Date & Location
                  </span>
                  <p className="font-medium text-foreground">
                    {dateResolved
                      ? new Date(dateResolved).toLocaleDateString('en-US', {
                          weekday: 'long',
                          year: 'numeric',
                          month: 'long',
                          day: 'numeric',
                        })
                      : 'Pending Resolution Date'}{' '}
                    at {resolvedLocation || 'BAC Office'}
                  </p>
                </div>

                <div className="space-y-1 pt-2 border-t border-default-100">
                  <span className="text-muted-foreground block text-[11px]">
                    Created By & Timestamp
                  </span>
                  <p className="font-medium text-foreground">
                    {createdBy}{' '}
                    {createdAt
                      ? `on ${new Date(createdAt).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' })}`
                      : ''}
                  </p>
                </div>
              </CardContent>
            </Card>

            {/* Approval & Endorsement Status Card */}
            <Card className="border border-default-200 shadow-sm">
              <CardHeader className="pb-3">
                <CardTitle className="text-sm font-semibold flex items-center gap-2">
                  <ShieldCheck className="h-4 w-4 text-emerald-600" />
                  Approval & Endorsement Status
                </CardTitle>
              </CardHeader>
              <CardContent className="space-y-3 text-xs">
                <div className="space-y-1 pb-2 border-b border-default-100">
                  <span className="text-muted-foreground block text-[11px]">
                    HOPE Approval Status
                  </span>
                  {approvedBy || approvedAt ? (
                    <div className="flex items-center gap-1.5 font-medium text-emerald-700">
                      <CheckCircle2 className="h-4 w-4 text-emerald-600" />
                      Approved by {approvedBy}{' '}
                      {approvedAt
                        ? `on ${new Date(approvedAt).toLocaleDateString('en-US')}`
                        : ''}
                    </div>
                  ) : isApproved ? (
                    <div className="flex items-center gap-1.5 font-medium text-emerald-700">
                      <CheckCircle2 className="h-4 w-4 text-emerald-600" />
                      Approved by HOPE
                    </div>
                  ) : (
                    <div className="flex items-center gap-1.5 font-medium text-amber-700">
                      <Clock className="h-4 w-4 text-amber-600" />
                      Pending Approval
                    </div>
                  )}
                </div>

                <div className="space-y-1.5 pt-1">
                  <span className="text-muted-foreground block text-[11px]">
                    Provisional BAC Representatives
                  </span>
                  <div className="flex items-center justify-between text-xs pt-1">
                    <span className="text-muted-foreground">End-user Rep:</span>
                    <span className="font-medium text-foreground">
                      {endUserRep}
                    </span>
                  </div>
                  {techRep && (
                    <div className="flex items-center justify-between text-xs pt-1">
                      <span className="text-muted-foreground">Tech Rep:</span>
                      <span className="font-medium text-foreground">
                        {techRep}
                      </span>
                    </div>
                  )}
                </div>
              </CardContent>
            </Card>
          </div>

          {/* Multi-Resolution Selector (when project has more than one BAC Resolution) */}
          {projectResolutions.length > 1 && (
            <div className="rounded-xl border border-default-200 bg-white p-3 flex flex-wrap items-center gap-2 text-xs">
              <span className="font-semibold text-muted-foreground mr-1">
                Project Resolutions ({projectResolutions.length}):
              </span>
              {projectResolutions.map((res) => {
                const isSelected = res.id === activeResolution?.id
                const isLocked = Boolean(
                  res.signatoriesLockedAtUtc ||
                    (res.status || '').toLowerCase() === 'approved',
                )
                return (
                  <Button
                    key={res.id}
                    type="button"
                    size="sm"
                    variant={isSelected ? 'default' : 'outline'}
                    onClick={() => setSelectedResolutionId(res.id)}
                    className="h-7 text-xs gap-1.5"
                  >
                    {isLocked && <Lock className="h-3 w-3" />}
                    <span>{res.resolutionNumber || res.id.slice(0, 8)}</span>
                    <span className="opacity-80 text-[10px]">({res.status})</span>
                  </Button>
                )
              })}
            </div>
          )}

          {/* Live Signatory Preview / Immutable Approved Snapshot */}
          <BacResolutionSignatoriesCard
            resolutionId={activeResolution?.id}
            resolutionNumber={activeResolution?.resolutionNumber || resolutionNumber}
          />
        </TabsContent>

        {/* TAB 2: PROCUREMENT SOURCE */}
        <TabsContent value="source" className="space-y-4">
          <Card className="border border-default-200 shadow-sm">
            <CardHeader className="pb-3">
              <div className="flex items-center justify-between">
                <CardTitle className="text-sm font-semibold flex items-center gap-2">
                  <Layers className="h-4 w-4 text-primary" />
                  Authoritative Procurement Source Information
                </CardTitle>
                <Badge className="bg-purple-600 text-white text-[10px] rounded-full px-3">
                  Path A: {isAppItemSource ? 'APP Item' : 'Consolidated PR'}
                </Badge>
              </div>
            </CardHeader>
            <CardContent className="space-y-4 text-xs">
              {isAppItemSource ? (
                <>
                  <div className="grid grid-cols-2 md:grid-cols-4 gap-4 p-4 rounded-xl bg-default-50 border border-default-200">
                    <div>
                      <span className="text-muted-foreground block text-[10px] font-semibold uppercase">
                        OFFICE / UNIT
                      </span>
                      <span className="font-semibold text-foreground text-sm">
                        {officeName || '—'}
                      </span>
                    </div>

                    <div>
                      <span className="text-muted-foreground block text-[10px] font-semibold uppercase">
                        PROCUREMENT MODE
                      </span>
                      <span className="font-semibold text-purple-600 text-sm">
                        {procurementMode || '—'}
                      </span>
                    </div>

                    <div>
                      <span className="text-muted-foreground block text-[10px] font-semibold uppercase">
                        SOURCE OF FUND
                      </span>
                      <span className="font-semibold text-foreground text-sm">
                        {fundSource || '—'}
                      </span>
                    </div>

                    <div>
                      <span className="text-muted-foreground block text-[10px] font-semibold uppercase">
                        APPROVED BUDGET (ABC)
                      </span>
                      <span className="font-bold text-emerald-700 text-sm">
                        ₱
                        {abc.toLocaleString('en-US', {
                          minimumFractionDigits: 2,
                        })}
                      </span>
                    </div>
                  </div>

                  {/* If multiple APP items are linked */}
                  {appItemLinks.length > 0 ? (
                    <div className="space-y-2">
                      <div className="flex items-center justify-between">
                        <span className="text-muted-foreground block text-[10px] font-bold uppercase tracking-wider">
                          LINKED APP LINE ITEMS ({appItemLinks.length})
                        </span>
                        {appItemLinks[0]?.appNumber && (
                          <Badge
                            variant="outline"
                            className="text-primary border-primary/30 text-[10px]"
                          >
                            {appItemLinks[0].appNumber}
                          </Badge>
                        )}
                      </div>
                      <div className="rounded-lg border border-default-200 overflow-hidden bg-white">
                        <table className="w-full text-xs">
                          <thead className="bg-default-50 border-b border-default-200">
                            <tr>
                              <th className="p-2 text-left font-bold text-default-700">
                                PAP Code
                              </th>
                              <th className="p-2 text-left font-bold text-default-700">
                                Item #
                              </th>
                              <th className="p-2 text-left font-bold text-default-700">
                                Description
                              </th>
                              <th className="p-2 text-left font-bold text-default-700">
                                Office
                              </th>
                              <th className="p-2 text-left font-bold text-default-700">
                                Mode
                              </th>
                              <th className="p-2 text-right font-bold text-default-700">
                                ABC
                              </th>
                            </tr>
                          </thead>
                          <tbody className="divide-y divide-default-100">
                            {appItemLinks.map((item, idx) => (
                              <tr key={item.id || idx}>
                                <td className="p-2 font-mono text-[11px] text-default-700">
                                  {item.papCode ? (
                                    <Badge
                                      variant="outline"
                                      className="font-mono text-[10px] bg-default-50"
                                    >
                                      {item.papCode}
                                    </Badge>
                                  ) : (
                                    <span className="text-muted-foreground">—</span>
                                  )}
                                </td>
                                <td className="p-2 font-semibold text-primary">
                                  {item.itemNumber || `#${idx + 1}`}
                                </td>
                                <td className="p-2 font-medium text-default-900">
                                  {item.description}
                                </td>
                                <td className="p-2 text-default-600">
                                  {item.officeName || '—'}
                                </td>
                                <td className="p-2 text-default-600">
                                  {item.procurementModeName || '—'}
                                </td>
                                <td className="p-2 text-right font-semibold text-emerald-700">
                                  ₱
                                  {item.effectiveABC.toLocaleString('en-US', {
                                    minimumFractionDigits: 2,
                                  })}
                                </td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    </div>
                  ) : (
                    <div className="space-y-2">
                      <span className="text-muted-foreground block text-[10px] font-bold uppercase tracking-wider">
                        ITEM SPECIFICATIONS & ALLOCATION DETAILS
                      </span>
                      <div className="rounded-lg border border-default-200 p-4 bg-white space-y-1 shadow-2xs">
                        <p className="font-bold text-default-900 text-sm">
                          {title}
                        </p>
                        <p className="text-muted-foreground text-xs">
                          Full Lot Allocation: ₱
                          {abc.toLocaleString('en-US', {
                            minimumFractionDigits: 2,
                          })}
                        </p>
                      </div>
                    </div>
                  )}
                </>
              ) : (
                <div className="space-y-4">
                  <div className="rounded-xl border border-default-200 p-4 bg-white dark:bg-card space-y-3 shadow-2xs">
                    <div className="flex items-center justify-between">
                      <span className="font-bold text-base text-primary flex items-center gap-1.5">
                        <FileText className="h-4 w-4" />
                        {cprNumber || 'Consolidated Purchase Request'}
                      </span>
                      {cprProcurementMode && (
                        <Badge className="bg-purple-600 text-white text-[10px] rounded-full px-2.5">
                          {cprProcurementMode}
                        </Badge>
                      )}
                    </div>
                    {cprDescription && (
                      <p className="text-xs text-foreground font-medium leading-relaxed">
                        {cprDescription}
                      </p>
                    )}
                    <div className="pt-2 border-t border-default-100 flex items-center justify-between text-xs">
                      <span className="text-muted-foreground">
                        Approved Budget (ABC):
                      </span>
                      <span className="font-bold text-emerald-700 text-sm">
                        ₱
                        {abc.toLocaleString('en-US', {
                          minimumFractionDigits: 2,
                        })}
                      </span>
                    </div>
                  </div>

                  {/* Consolidated PR Itemized Table */}
                  <div className="space-y-2">
                    <div className="flex items-center justify-between">
                      <span className="text-muted-foreground block text-[10px] font-bold uppercase tracking-wider">
                        CONSOLIDATED PR LINE ITEMS ({cprItems.length})
                      </span>
                      {cprNumber && (
                        <Badge
                          variant="outline"
                          className="text-primary border-primary/30 text-[10px]"
                        >
                          {cprNumber}
                        </Badge>
                      )}
                    </div>

                    {cprItems.length > 0 ? (
                      <div className="rounded-lg border border-default-200 overflow-hidden bg-white dark:bg-card">
                        <table className="w-full text-xs">
                          <thead className="bg-default-50 dark:bg-muted/40 border-b border-default-200">
                            <tr>
                              <th className="p-2.5 text-left font-bold text-default-700 w-10">
                                #
                              </th>
                              <th className="p-2.5 text-left font-bold text-default-700">
                                Item Description & Specifications
                              </th>
                              <th className="p-2.5 text-left font-bold text-default-700">
                                Originating PR
                              </th>
                              <th className="p-2.5 text-left font-bold text-default-700">
                                Requesting Office
                              </th>
                              <th className="p-2.5 text-center font-bold text-default-700">
                                Qty & Unit
                              </th>
                              <th className="p-2.5 text-right font-bold text-default-700">
                                Unit Cost
                              </th>
                              <th className="p-2.5 text-right font-bold text-default-700">
                                Total ABC
                              </th>
                              <th className="p-2.5 text-center font-bold text-default-700 w-16">
                                Actions
                              </th>
                            </tr>
                          </thead>
                          <tbody className="divide-y divide-default-100">
                            {cprItems.map((cItem, idx) => (
                              <tr
                                key={cItem.id || idx}
                                onClick={() => {
                                  setSelectedCprItem(cItem)
                                  setIsCprModalOpen(true)
                                }}
                                className="hover:bg-muted/40 cursor-pointer transition-colors"
                              >
                                <td className="p-2.5 font-semibold text-muted-foreground text-center">
                                  {idx + 1}
                                </td>
                                <td className="p-2.5">
                                  <div className="font-semibold text-foreground">
                                    {cItem.itemName}
                                  </div>
                                  {cItem.description && (
                                    <div className="text-[11px] text-muted-foreground line-clamp-1 mt-0.5">
                                      {cItem.description}
                                    </div>
                                  )}
                                  {cItem.category && (
                                    <Badge
                                      variant="secondary"
                                      className="text-[9px] py-0 px-1 mt-1 font-normal"
                                    >
                                      {cItem.category}
                                    </Badge>
                                  )}
                                </td>
                                <td className="p-2.5">
                                  {cItem.prNumber ? (
                                    <Badge
                                      variant="outline"
                                      className="font-mono text-[10px] bg-muted/30"
                                    >
                                      {cItem.prNumber}
                                    </Badge>
                                  ) : (
                                    <span className="text-muted-foreground">—</span>
                                  )}
                                </td>
                                <td className="p-2.5 text-default-600">
                                  {cItem.officeName || '—'}
                                </td>
                                <td className="p-2.5 text-center font-medium">
                                  {cItem.quantity} {cItem.unit || 'unit'}
                                </td>
                                <td className="p-2.5 text-right text-muted-foreground">
                                  ₱{cItem.unitPrice.toLocaleString('en-US', { minimumFractionDigits: 2 })}
                                </td>
                                <td className="p-2.5 text-right font-bold text-emerald-700 dark:text-emerald-400">
                                  ₱{cItem.totalAmount.toLocaleString('en-US', { minimumFractionDigits: 2 })}
                                </td>
                                <td className="p-2.5 text-center">
                                  <Button
                                    variant="ghost"
                                    size="sm"
                                    className="h-7 w-7 p-0"
                                    onClick={(e) => {
                                      e.stopPropagation()
                                      setSelectedCprItem(cItem)
                                      setIsCprModalOpen(true)
                                    }}
                                  >
                                    <Eye className="h-3.5 w-3.5 text-muted-foreground" />
                                  </Button>
                                </td>
                              </tr>
                            ))}
                          </tbody>
                          <tfoot className="bg-default-50/70 dark:bg-muted/30 border-t border-default-200 text-xs font-semibold">
                            <tr>
                              <td colSpan={4} className="p-2.5 text-muted-foreground">
                                Total Items: {cprItems.length}
                              </td>
                              <td colSpan={2} className="p-2.5 text-right text-muted-foreground">
                                Aggregate Project ABC:
                              </td>
                              <td className="p-2.5 text-right font-bold text-emerald-700 dark:text-emerald-400 text-sm">
                                ₱{cprItems.reduce((acc, it) => acc + (it.totalAmount || 0), 0).toLocaleString('en-US', { minimumFractionDigits: 2 })}
                              </td>
                              <td></td>
                            </tr>
                          </tfoot>
                        </table>
                      </div>
                    ) : (
                      <div className="py-6 px-4 text-center border border-dashed rounded-lg bg-muted/10 text-muted-foreground text-xs">
                        No line items found in this Consolidated Purchase Request.
                      </div>
                    )}
                  </div>
                </div>
              )}
            </CardContent>
          </Card>
        </TabsContent>

        {/* TAB 3: RESOLUTION CLAUSES */}
        <TabsContent value="clauses" className="space-y-4">
          {/* WHEREAS CLAUSES */}
          <Card className="border border-default-200 shadow-sm">
            <CardHeader className="pb-3">
              <CardTitle className="text-sm font-semibold flex items-center gap-2">
                <FileText className="h-4 w-4 text-primary" />
                WHEREAS Clauses ({activeWhereasList.length})
              </CardTitle>
            </CardHeader>
            <CardContent className="space-y-3 text-xs">
              {activeWhereasList.length > 0 ? (
                activeWhereasList.map((clause, idx) => (
                  <div
                    key={clause.id || idx}
                    className="p-3.5 rounded-xl border border-default-200 bg-white space-y-1.5"
                  >
                    <div className="text-xs font-serif leading-relaxed">
                      <span className="font-bold font-sans text-purple-600 mr-1.5 inline-block">
                        {clause.name}
                      </span>
                      <span className="text-foreground">{clause.body}</span>
                    </div>
                  </div>
                ))
              ) : (
                <div className="rounded-xl border border-dashed border-default-300 bg-default-50/50 p-6 text-center text-xs text-muted-foreground">
                  No WHEREAS clauses configured.
                </div>
              )}
            </CardContent>
          </Card>

          {/* NOW, THEREFORE CLAUSES (IF PRESENT) */}
          {nowThereforeClauseLinks.length > 0 && (
            <Card className="border border-default-200 shadow-sm">
              <CardHeader className="pb-3">
                <CardTitle className="text-sm font-semibold flex items-center gap-2">
                  <FileText className="h-4 w-4 text-primary" />
                  NOW, THEREFORE Clauses ({nowThereforeClauseLinks.length})
                </CardTitle>
              </CardHeader>
              <CardContent className="space-y-3 text-xs">
                {nowThereforeClauseLinks.map((clause, idx) => (
                  <div
                    key={clause.id || idx}
                    className="p-3.5 rounded-xl border border-default-200 bg-white space-y-1.5"
                  >
                    <div className="text-xs font-serif leading-relaxed">
                      <span className="font-bold font-sans text-primary mr-1.5 inline-block">
                        {clause.name}
                      </span>
                      <span className="text-foreground">{clause.body}</span>
                    </div>
                  </div>
                ))}
              </CardContent>
            </Card>
          )}

          {/* RESOLVED CLAUSES (IF PRESENT) */}
          {resolvedClauseLinks.length > 0 && (
            <Card className="border border-default-200 shadow-sm">
              <CardHeader className="pb-3">
                <CardTitle className="text-sm font-semibold flex items-center gap-2">
                  <FileText className="h-4 w-4 text-emerald-600" />
                  RESOLVED Clauses ({resolvedClauseLinks.length})
                </CardTitle>
              </CardHeader>
              <CardContent className="space-y-3 text-xs">
                {resolvedClauseLinks.map((clause, idx) => (
                  <div
                    key={clause.id || idx}
                    className="p-3.5 rounded-xl border border-default-200 bg-white space-y-1.5"
                  >
                    <div className="text-xs font-serif leading-relaxed">
                      <span className="font-bold font-sans text-emerald-700 mr-1.5 inline-block">
                        {clause.name}
                      </span>
                      <span className="text-foreground">{clause.body}</span>
                    </div>
                  </div>
                ))}
              </CardContent>
            </Card>
          )}

          <BacResolutionSignatoriesCard
            resolutionId={activeResolution?.id}
            resolutionNumber={activeResolution?.resolutionNumber || resolutionNumber}
          />
        </TabsContent>

        {/* TAB 4: LINKED PRS & SCHED */}
        {!isAppItemSource && (
          <TabsContent value="linked" className="space-y-4">
            <Card className="border border-default-200 shadow-sm">
              <CardHeader className="pb-3">
                <div className="flex items-center justify-between">
                  <CardTitle className="text-sm font-semibold flex items-center gap-2">
                    <LinkIcon className="h-4 w-4 text-primary" />
                    Linked Consolidated PR (1)
                  </CardTitle>
                </div>
              </CardHeader>
              <CardContent className="p-4">
                <div className="rounded-xl border border-default-200 p-4 bg-white space-y-2 shadow-2xs">
                  <div className="flex items-center justify-between">
                    <span className="font-bold text-sm text-primary flex items-center gap-1.5">
                      <FileText className="h-4 w-4" />
                      {cprNumber || 'Consolidated PR'}
                    </span>
                    {cprProcurementMode && (
                      <Badge className="bg-purple-600 text-white text-[10px] rounded-full px-2.5">
                        {cprProcurementMode}
                      </Badge>
                    )}
                  </div>
                  {cprDescription && (
                    <p className="text-xs text-muted-foreground">
                      {cprDescription}
                    </p>
                  )}
                </div>
              </CardContent>
            </Card>

            {selectedId && (
              <BiddingScheduleGanttStrip
                bacResolutionId={selectedId}
                bacResolutionNumber={resolutionNumber}
                action={
                  <Button
                    asChild
                    size="sm"
                    variant="outline"
                    className="gap-1.5 text-xs border-primary/30 text-primary hover:bg-primary/5 shadow-2xs"
                  >
                    <Link
                      to="/v2/bac-resolutions/$resolutionId/bidding-schedule"
                      params={{ resolutionId: selectedId }}
                    >
                      <CalendarRange className="h-3.5 w-3.5" />
                      Open Schedule Workspace
                    </Link>
                  </Button>
                }
              />
            )}
          </TabsContent>
        )}

        {/* TAB 5: AUDIT TRAIL */}
        <TabsContent value="audit" className="space-y-4">
          <Card className="border border-default-200 shadow-sm">
            <CardHeader className="pb-3">
              <CardTitle className="text-sm font-semibold flex items-center gap-2">
                <History className="h-4 w-4 text-primary" />
                Activity Log
              </CardTitle>
            </CardHeader>
            <CardContent className="space-y-3 text-xs">
              {activityLog.length > 0 ? (
                activityLog.map((log) => (
                  <div
                    key={log.id}
                    className="p-3.5 rounded-xl border border-default-200 bg-white flex items-start justify-between"
                  >
                    <div className="space-y-1">
                      <span className="font-bold text-foreground block text-xs">
                        {log.action}
                      </span>
                      <span className="text-muted-foreground text-[11px] block">
                        By {log.actor}
                      </span>
                      {log.note && (
                        <p className="text-muted-foreground text-xs">
                          {log.note}
                        </p>
                      )}
                    </div>
                    <span className="text-muted-foreground text-[11px] font-mono">
                      {log.timestamp}
                    </span>
                  </div>
                ))
              ) : (
                <div className="p-3.5 rounded-xl border border-default-200 bg-white flex items-start justify-between">
                  <div className="space-y-1">
                    <span className="font-bold text-foreground block text-xs">
                      Project Created
                    </span>
                    <span className="text-muted-foreground text-[11px] block">
                      By {createdBy}
                    </span>
                    <p className="text-muted-foreground text-xs">
                      BAC Resolution initialized in system.
                    </p>
                  </div>
                  {createdAt && (
                    <span className="text-muted-foreground text-[11px] font-mono">
                      {new Date(createdAt).toLocaleDateString('en-US')}
                    </span>
                  )}
                </div>
              )}
            </CardContent>
          </Card>
        </TabsContent>
      </Tabs>

      {selectedId && (
        <>
          <ApproveBacResolutionDialog
            open={approveOpen}
            onOpenChange={setApproveOpen}
            bacResolutionId={activeResolution?.id || ''}
            resolutionNumber={activeResolution?.resolutionNumber || resolutionNumber}
            signatoriesPreview={signatoriesPreview}
            isSubmitting={isApproving}
            onApprove={handleApprove}
          />
          <ReturnBacResolutionDialog
            open={returnOpen}
            onOpenChange={setReturnOpen}
            bacResolutionId={selectedId}
            onReturn={handleReturn}
          />
        </>
      )}

      <ConsolidatedPrItemDetailsModal
        open={isCprModalOpen}
        onOpenChange={setIsCprModalOpen}
        item={selectedCprItem}
      />
    </div>
  )
}

export default DetailsPanel
