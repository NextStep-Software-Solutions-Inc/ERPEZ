import { useMemo, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useSearch, useNavigate } from '@tanstack/react-router'
import api from '@/services/api'
import {
  AlertCircle,
  Award,
  Calculator,
  FileCheck2,
  FolderOpen,
  RefreshCw,
  Sparkles,
} from 'lucide-react'
import { AwardRecommendationTab } from '../components/AwardRecommendationTab'
import { BacResolutionModal } from '../components/BacResolutionModal'
import { BidEvaluationTab } from '../components/BidEvaluationTab'
import { BidOpeningTab } from '../components/BidOpeningTab'
import { PostQualificationTab } from '../components/PostQualificationTab'
import {
  bidEvaluationQueryKeys,
  useProjectBidEvaluation,
} from '../hooks/useBidEvaluationApi'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import type { PublicBiddingProject } from '../types'

interface ApiProjectItem {
  id: string
  title?: string
  abc?: number
  contractNo?: string
  status?: string
  bidEvaluationCriteria?: string
  bidSubmissionCount?: number
  hasBiddingEvaluation?: boolean
  hasAwardRecommendation?: boolean
  appItem?: {
    bidEvaluationCriteria?: string
  }
}

interface EvaluationProjectOption extends PublicBiddingProject {
  bidSubmissionCount: number
  hasBiddingEvaluation: boolean
  hasAwardRecommendation: boolean
}

function getBiddingIndicator(project: EvaluationProjectOption): {
  label: string
  className: string
  priority: number
} {
  if (project.hasAwardRecommendation) {
    return {
      label: 'Award Recommended',
      className: 'bg-emerald-50 text-emerald-700 border-emerald-200',
      priority: 3,
    }
  }
  if (project.hasBiddingEvaluation) {
    return {
      label: 'Bidding Results',
      className: 'bg-purple-50 text-purple-700 border-purple-200',
      priority: 2,
    }
  }
  if (project.bidSubmissionCount > 0) {
    return {
      label: `Ongoing (${project.bidSubmissionCount} ${project.bidSubmissionCount === 1 ? 'bid' : 'bids'})`,
      className: 'bg-blue-50 text-blue-700 border-blue-200',
      priority: 1,
    }
  }
  return {
    label: 'No Bids Yet',
    className: 'bg-default-100 text-muted-foreground border-default-200',
    priority: 0,
  }
}

export function BidEvaluationPage() {
  const search = useSearch({ strict: false }) as { projectId?: string }
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [selectedProjectId, setSelectedProjectId] = useState<string>(search.projectId ?? '')

  const {
    data: projects = [],
    isLoading,
    isFetching,
    error,
    refetch,
  } = useQuery<EvaluationProjectOption[]>({
    queryKey: ['bac-projects-for-evaluation'],
    queryFn: async () => {
      const res = await api.get<{ data?: { items?: ApiProjectItem[] } | ApiProjectItem[] }>('/bac/projects?pageSize=50')
      const rawData = res.data?.data
      const items: ApiProjectItem[] = Array.isArray(rawData)
        ? rawData
        : (rawData?.items ?? [])

      return items
        .map((p): EvaluationProjectOption => ({
          id: p.id,
          projectName: p.title || 'Untitled Project',
          abc: Number(p.abc || 0),
          resolutionNumber: p.contractNo || (p.id ? p.id.substring(0, 8) : 'BAC-PROJ'),
          governingLaw: 'RA_12009',
          awardCriterion: p.appItem?.bidEvaluationCriteria || p.bidEvaluationCriteria || undefined,
          projectStatus: p.status === 'Approved' ? 'Approved' : 'Active',
          suppliers: [],
          bidSubmissionCount: Number(p.bidSubmissionCount ?? 0),
          hasBiddingEvaluation: Boolean(p.hasBiddingEvaluation),
          hasAwardRecommendation: Boolean(p.hasAwardRecommendation),
        }))
        .sort((a, b) => getBiddingIndicator(b).priority - getBiddingIndicator(a).priority)
    },
    staleTime: 60_000,
  })

  const selectedId = useMemo(() => {
    if (search.projectId && projects.some((p) => p.id === search.projectId)) {
      return search.projectId
    }
    if (selectedProjectId && projects.some((p) => p.id === selectedProjectId)) {
      return selectedProjectId
    }
    return projects[0]?.id || ''
  }, [search.projectId, selectedProjectId, projects])

  const activeProject = projects.find((p) => p.id === selectedId) ?? projects[0]

  const { data: projectEvaluation } = useProjectBidEvaluation(activeProject?.id)
  const effectiveAwardCriterion = projectEvaluation?.awardCriterion || activeProject?.awardCriterion
  const effectiveTechnicalWeight = projectEvaluation?.technicalWeight ?? activeProject?.technicalWeight
  const effectiveFinancialWeight = projectEvaluation?.financialWeight ?? activeProject?.financialWeight

  const handleSelectProject = (newId: string) => {
    setSelectedProjectId(newId)
    void navigate({
      to: '/v2/bid-evaluation',
      search: { projectId: newId },
    })
  }

  const handleRefresh = () => {
    void refetch()
    void queryClient.invalidateQueries({ queryKey: bidEvaluationQueryKeys.all })
  }

  const [isModalOpen, setIsModalOpen] = useState(false)
  const [activeTab, setActiveTab] = useState('opening')

  const formatCurrency = (val: number) => {
    return new Intl.NumberFormat('en-PH', {
      style: 'currency',
      currency: 'PHP',
    }).format(val)
  }

  if (isLoading) {
    return (
      <div className="w-full h-64 flex flex-col items-center justify-center gap-3">
        <RefreshCw className="h-7 w-7 animate-spin text-primary" />
        <p className="text-xs text-muted-foreground">Loading public bidding projects...</p>
      </div>
    )
  }

  if (error) {
    return (
      <div className="w-full h-64 flex flex-col items-center justify-center gap-3 text-center">
        <AlertCircle className="h-7 w-7 text-destructive" />
        <p className="text-sm font-medium text-destructive">Failed to load public bidding projects.</p>
        <Button variant="outline" size="sm" onClick={() => void refetch()}>
          Retry
        </Button>
      </div>
    )
  }

  if (!activeProject) {
    return (
      <div className="w-full h-64 flex flex-col items-center justify-center gap-3 text-center border rounded-lg bg-muted/20 p-6">
        <FileCheck2 className="h-8 w-8 text-muted-foreground" />
        <p className="text-sm font-semibold">No Public Bidding Projects Available</p>
        <p className="text-xs text-muted-foreground max-w-md">
          Create and approve a procurement project in the BAC workspace to begin bid opening, evaluation, and post-qualification.
        </p>
      </div>
    )
  }

  return (
    <div className="w-full space-y-6">
      {/* 1. HEADER CARD */}
      <Card className="bg-gradient-to-r from-primary/10 to-primary/5 border-primary/20 shadow-sm overflow-hidden relative">
        <CardHeader className="py-6">
          <div className="flex items-center justify-between">
            <div className="space-y-2">
              <CardTitle className="text-3xl font-extrabold tracking-tight text-default-900">
                Bid Opening, Evaluation & Post-Qualification
              </CardTitle>
              <CardDescription className="text-base text-muted-foreground max-w-3xl">
                Official BAC workspace to verify submitted packages, unseal Envelope 2, mathematically rank bids, and manage post-qualification.
              </CardDescription>
            </div>
            <Badge variant="outline" className="h-fit px-3 py-1 font-semibold border-primary/30 text-primary-700 bg-primary/5 shadow-sm">
              <FileCheck2 className="h-3.5 w-3.5 mr-1.5 text-primary" /> BAC Public Bidding Workspace
            </Badge>
          </div>
        </CardHeader>
      </Card>

      {/* 2. PROJECT SELECTOR CARD */}
      <Card className="border border-default-200 shadow-sm bg-white hover:shadow-md transition-shadow duration-200">
        <CardHeader className="py-4 flex flex-col md:flex-row md:items-center justify-between gap-4">
          <div className="space-y-1">
            <CardTitle className="text-sm font-bold text-default-900 uppercase tracking-wider flex items-center gap-1.5">
              <Sparkles className="h-4 w-4 text-primary" /> Active Project Selection
            </CardTitle>
            <CardDescription className="text-xs text-muted-foreground">
              Select a public bidding project to record bid opening, execute evaluation, and track post-qualification.
            </CardDescription>
          </div>
          <div className="flex items-center gap-3">
            <span className="text-sm font-semibold text-default-800 whitespace-nowrap">Active Project:</span>
            <Select value={activeProject?.id} onValueChange={handleSelectProject}>
              <SelectTrigger className="w-[460px] max-w-full bg-white text-default-900 border-default-300 hover:border-default-400 shadow-sm focus:ring-2 focus:ring-primary/20 h-10 transition-colors gap-2">
                <div className="flex items-center justify-between gap-2 min-w-0 flex-1 overflow-hidden">
                  {activeProject ? (
                    <>
                      <span className="truncate text-left text-sm">
                        <span className="font-semibold text-primary">{activeProject.resolutionNumber}</span>
                        <span className="text-muted-foreground mx-1.5">·</span>
                        <span>{activeProject.projectName}</span>
                      </span>
                      <Badge
                        variant="outline"
                        className={`shrink-0 text-[10px] px-1.5 py-0 font-semibold ${getBiddingIndicator(activeProject).className}`}
                      >
                        {getBiddingIndicator(activeProject).label}
                      </Badge>
                    </>
                  ) : (
                    <SelectValue placeholder="Choose project..." />
                  )}
                </div>
              </SelectTrigger>
              <SelectContent className="w-[480px] max-w-[92vw]">
                {projects.map((p) => {
                  const indicator = getBiddingIndicator(p)
                  return (
                    <SelectItem
                      key={p.id}
                      value={p.id}
                      className="py-2 pl-3 pr-9 [&>span:last-child]:w-full [&>span:last-child]:min-w-0 [&>span:last-child]:overflow-hidden"
                    >
                      <div className="flex flex-col gap-0.5 min-w-0 w-full pr-1">
                        <div className="flex items-center gap-2 min-w-0">
                          <span className="font-semibold text-xs text-primary shrink-0">
                            {p.resolutionNumber}
                          </span>
                          <Badge
                            variant="outline"
                            className={`shrink-0 text-[10px] px-1.5 py-0 leading-4 font-semibold ${indicator.className}`}
                          >
                            {indicator.label}
                          </Badge>
                        </div>
                        <span className="text-xs text-default-700 truncate block" title={p.projectName}>
                          {p.projectName}
                        </span>
                      </div>
                    </SelectItem>
                  )
                })}
              </SelectContent>
            </Select>
            <Button
              variant="outline"
              size="icon"
              onClick={handleRefresh}
              disabled={isFetching}
              title="Refresh Projects & Evaluation Data"
              className="bg-default-50 hover:bg-default-100 border-default-250 hover:border-default-300 text-default-600 h-10 w-10 transition-colors"
            >
              <RefreshCw className={`h-4 w-4 ${isFetching ? 'animate-spin' : ''}`} />
            </Button>
          </div>
        </CardHeader>
      </Card>

      {/* 3. PROJECT HEADS & STATE BRIEF */}
      <div className="grid gap-4 md:grid-cols-4">
        {/* Governing Law */}
        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-blue-500 hover:translate-y-[-2px] transition-all duration-200">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">Governing Law</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-xl font-extrabold text-default-900">
              RA 12009
            </div>
            <p className="text-[11px] text-muted-foreground mt-1">
              BAC SLA: <span className="font-semibold text-blue-600">10 Days</span>
            </p>
          </CardContent>
        </Card>

        {/* Award Criterion */}
        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-purple-500 hover:translate-y-[-2px] transition-all duration-200">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">Award Criterion</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-xl font-extrabold text-default-900">
              {effectiveAwardCriterion === 'LCRB'
                ? 'LCRB (Lowest Price)'
                : effectiveAwardCriterion === 'MEARB'
                ? 'MEARB (Weighted Total)'
                : effectiveAwardCriterion === 'MARB'
                ? 'MARB (Quality-First)'
                : effectiveAwardCriterion === 'HRRB'
                ? 'HRRB (Consulting)'
                : effectiveAwardCriterion === 'SRRB'
                ? 'SRRB (Single Rated)'
                : effectiveAwardCriterion === 'LCCRB'
                ? 'LCCRB (Life-Cycle Cost)'
                : effectiveAwardCriterion
                ? effectiveAwardCriterion
                : 'Not Established'}
            </div>
            <p className="text-[11px] text-muted-foreground mt-1">
              {(effectiveAwardCriterion === 'MEARB' || effectiveAwardCriterion === 'HRRB' || effectiveAwardCriterion === 'SRRB')
                ? (effectiveTechnicalWeight != null && effectiveFinancialWeight != null
                    ? `Split: ${effectiveTechnicalWeight}% Tech / ${effectiveFinancialWeight}% Fin`
                    : effectiveAwardCriterion === 'MEARB'
                    ? 'Weights Not Configured'
                    : 'Quality-Based Evaluation (QBE)')
                : effectiveAwardCriterion === 'MARB'
                ? 'Criteria: Highest Quality Rating (≤ ABC)'
                : effectiveAwardCriterion === 'LCCRB'
                ? 'Criteria: Lowest Life-Cycle Cost (≤ ABC)'
                : effectiveAwardCriterion === 'LCRB'
                ? 'Criteria: Lowest Financial Bid (≤ ABC)'
                : 'Criterion established during evaluation'}
            </p>
          </CardContent>
        </Card>

        {/* Approved Budget (ABC) */}
        <Card className="border border-default-200 shadow-sm bg-white border-l-4 border-l-amber-500 hover:translate-y-[-2px] transition-all duration-200">
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">Approved Budget (ABC)</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="text-xl font-extrabold text-default-900">
              {formatCurrency(activeProject.abc)}
            </div>
            <p className="text-[11px] text-muted-foreground mt-1">
              Maximum allowable contract budget
            </p>
          </CardContent>
        </Card>

        {/* Project Status */}
        <Card className={`border border-default-200 shadow-sm bg-white border-l-4 hover:translate-y-[-2px] transition-all duration-200 ${
          activeProject.projectStatus === 'Active' 
            ? 'border-l-info' 
            : activeProject.projectStatus === 'Pending_HoPE_Approval' 
            ? 'border-l-warning' 
            : 'border-l-success'
        }`}>
          <CardHeader className="pb-2">
            <CardTitle className="text-xs font-bold uppercase tracking-wider text-muted-foreground">Project Status</CardTitle>
          </CardHeader>
          <CardContent>
            <div className="flex items-center gap-1.5 mt-0.5">
              <Badge 
                variant="outline" 
                color={
                  activeProject.projectStatus === 'Active' 
                    ? 'info' 
                    : activeProject.projectStatus === 'Pending_HoPE_Approval' 
                    ? 'warning' 
                    : 'success'
                } 
                className="font-bold"
              >
                {activeProject.projectStatus === 'Active' 
                  ? 'Active Evaluation' 
                  : activeProject.projectStatus === 'Pending_HoPE_Approval' 
                  ? 'Pending HoPE Approval' 
                  : 'Approved'}
              </Badge>
            </div>
            <p className="text-[11px] text-muted-foreground mt-1">
              {activeProject.projectStatus === 'Active' 
                ? 'Evaluation & post-qual phase' 
                : activeProject.projectStatus === 'Pending_HoPE_Approval'
                ? 'Recommended for Award'
                : 'Resolution signed & approved'}
            </p>
          </CardContent>
        </Card>
      </div>

      {/* 5. WORKFLOW TABS (Phases 2, 3, 4, 5 Live API Integration) */}
      <Tabs value={activeTab} onValueChange={setActiveTab} className="w-full space-y-4">
        <TabsList className="bg-default-100 p-1 rounded-lg border border-default-200">
          <TabsTrigger value="opening" className="gap-2 font-bold text-xs">
            <FolderOpen className="h-4 w-4 text-primary" />
            1. Bid Opening
          </TabsTrigger>
          <TabsTrigger value="evaluation" className="gap-2 font-bold text-xs">
            <Calculator className="h-4 w-4 text-purple-600" />
            2. Evaluation & Ranking
          </TabsTrigger>
          <TabsTrigger value="postqual" className="gap-2 font-bold text-xs">
            <Sparkles className="h-4 w-4 text-amber-600" />
            3. Post-Qualification
          </TabsTrigger>
          <TabsTrigger value="award" className="gap-2 font-bold text-xs">
            <Award className="h-4 w-4 text-emerald-600" />
            4. Award Recommendation
          </TabsTrigger>
        </TabsList>

        {/* TAB 1: BID OPENING (LIVE API) */}
        <TabsContent value="opening" className="space-y-4">
          <BidOpeningTab
            projectId={activeProject.id}
            projectName={activeProject.projectName}
            abc={activeProject.abc}
          />
        </TabsContent>

        {/* TAB 2: AUTHORITATIVE BID EVALUATION & RANKING (LIVE API) */}
        <TabsContent value="evaluation" className="space-y-4">
          <BidEvaluationTab
            projectId={activeProject.id}
            projectName={activeProject.projectName}
            abc={activeProject.abc}
            awardCriterion={effectiveAwardCriterion}
            technicalWeight={effectiveTechnicalWeight}
            financialWeight={effectiveFinancialWeight}
          />
        </TabsContent>

        {/* TAB 3: POST-QUALIFICATION WORKSPACE (LIVE API) */}
        <TabsContent value="postqual" className="space-y-4">
          <PostQualificationTab
            projectId={activeProject.id}
            projectName={activeProject.projectName}
          />
        </TabsContent>

        {/* TAB 4: AWARD RECOMMENDATION (LIVE API) */}
        <TabsContent value="award" className="space-y-4">
          <AwardRecommendationTab
            projectId={activeProject.id}
            projectName={activeProject.projectName}
          />
        </TabsContent>
      </Tabs>

      <BacResolutionModal
        isOpen={isModalOpen}
        onClose={() => setIsModalOpen(false)}
        draft={activeProject?.bacResolutionDraft}
      />
    </div>
  )
}
