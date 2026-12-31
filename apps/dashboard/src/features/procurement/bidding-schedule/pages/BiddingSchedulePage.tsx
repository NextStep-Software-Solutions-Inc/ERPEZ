import { BiddingScheduleWorkspace } from '../components/BiddingScheduleWorkspace'
import { PageContainerDashtail } from '@/components/v2'
import { useBacResolution } from '../../bac-resolution/handlers/hooks'
import type { BacResolutionListRoutePath } from '../../bac-resolution/types'

interface BiddingSchedulePageProps {
  bacResolutionId: string
  highlightMilestoneKey?: string
  backTo?: BacResolutionListRoutePath
  backLabel?: string
}

export function BiddingSchedulePage({
  bacResolutionId,
  highlightMilestoneKey,
  backTo = '/v2/bac-resolutions',
  backLabel,
}: BiddingSchedulePageProps) {
  const { data: resolutionResponse } = useBacResolution({
    pathParams: { id: bacResolutionId },
    queryParams: {},
  })
  const resolutionNumber =
    resolutionResponse?.data?.resolutionNumber || 'BAC Resolution'
  const projectTitle = resolutionResponse?.data?.title?.trim()

  const resolvedBackTo =
    backTo === '/v2/bac-resolutions'
      ? {
          to: '/v2/bac-resolutions/$resolutionId' as const,
          params: { resolutionId: bacResolutionId },
        }
      : {
          to: backTo,
          search: { selectedResolutionId: bacResolutionId },
        }

  const resolvedBackLabel =
    backLabel || `Back to ${resolutionNumber}`

  return (
    <PageContainerDashtail
      title={
        projectTitle
          ? `${resolutionNumber} — ${projectTitle}`
          : `${resolutionNumber} — Bidding Schedule`
      }
      description="Bidding Schedule — Generate and manage the legally compliant bidding calendar for this procurement project."
      headerVariant="branded"
      mode="simple"
      contentType="default"
      backTo={resolvedBackTo}
      backLabel={resolvedBackLabel}
      containerClassName="h-full min-h-0"
      contentClassName="space-y-4"
    >
      <BiddingScheduleWorkspace
        bacResolutionId={bacResolutionId}
        highlightMilestoneKey={highlightMilestoneKey}
        bacListRoutePath={backTo}
      />
    </PageContainerDashtail>
  )
}
