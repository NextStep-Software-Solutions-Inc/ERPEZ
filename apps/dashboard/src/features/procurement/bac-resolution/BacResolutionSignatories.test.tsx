import { describe, expect, it, vi, beforeEach } from 'vitest'
import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import api from '@/services/api'
import { bacTwgApi } from '@/features/procurement/bac-twg-management/api'
import type { BACCommitteeDto } from '@/features/procurement/bac-twg-management/types'
import { BacCommitteeSelectorField } from './components/BacCommitteeSelectorField'
import { BacResolutionSignatoriesCard } from './components/BacResolutionSignatoriesCard'
import { ApproveBacResolutionDialog } from './dialogs/ApproveBacResolutionDialog'
import { approveSpecificBacResolutionRequest } from './handlers/approveSpecificBacResolutionRequest'
import { useUpdateBacResolution } from './handlers/hooks'
import {
  canApproveBacResolution,
  isBacCommitteeEditableStatus,
} from './hooks/useActiveBacCommittees'
import type { ResolvedBacResolutionSignatories } from './types'

vi.mock('@/services/api', () => {
  const mockApi = {
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
  }
  return { default: mockApi, api: mockApi }
})

vi.mock('@/features/procurement/bac-twg-management/api', () => ({
  bacTwgApi: {
    getCommittees: vi.fn(),
  },
}))

function createWrapper() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  })
  return function Wrapper({ children }: { children: ReactNode }) {
    return (
      <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
    )
  }
}

const makeCommittee = (overrides: Partial<BACCommitteeDto> = {}): BACCommitteeDto => ({
  id: 'comm-bac-1',
  tenantId: 'tenant-1',
  code: 'BAC-I',
  name: 'Bids and Awards Committee I',
  committeeType: 'BAC',
  customClassification: 'Goods & Consulting',
  isActive: true,
  activeAppointmentCount: 4,
  createdAt: '2026-01-01T00:00:00Z',
  ...overrides,
})

const validPreview: ResolvedBacResolutionSignatories = {
  snapshot: {
    schemaVersion: 1,
    sourceMode: 'Appointments',
    committeeId: 'comm-bac-1',
    committeeCode: 'BAC-I',
    committeeName: 'Bids and Awards Committee I',
    resolvedAsOfDate: '2026-06-15',
    endUserRepName: 'ENGR. JUAN DELA CRUZ',
    endUserRepPosition: 'End-User Representative',
    techRepName: 'ENGR. MARIA SANTOS',
    techRepPosition: 'Technical Representative',
    bacMembers: [
      {
        appointmentId: 'appt-1',
        fullName: 'ATTY. JONATHAN S. OCHE',
        position: 'BAC I Chairperson',
        roleLabel: 'BAC I Chairperson',
        appointmentRole: 'Chairperson',
        order: 1,
      },
      {
        appointmentId: 'appt-2',
        fullName: 'ATTY. NIVRA LYN K. EMPIALES',
        position: 'BAC I Vice-Chairperson',
        roleLabel: 'BAC I Vice-Chairperson',
        appointmentRole: 'ViceChairperson',
        order: 2,
      },
    ],
    headOfAgencyName: 'DR. ALEJANDRO V. DELA CRUZ',
    headOfAgencyTitle: 'Head of the Procuring Entity',
    lockedAtUtc: null,
    lockedBy: null,
  },
  warnings: [],
  blockingErrors: [],
  isValidForFinalization: true,
}

const invalidMultiCommitteePreview: ResolvedBacResolutionSignatories = {
  ...validPreview,
  snapshot: {
    ...validPreview.snapshot,
    committeeId: null,
    committeeCode: null,
    committeeName: null,
    bacMembers: [],
  },
  blockingErrors: [
    'Multiple BAC committees (2) exist for this tenant. Explicitly select the responsible BAC committee before submitting or approving this resolution.',
  ],
  isValidForFinalization: false,
}

const lockedSnapshotPreview: ResolvedBacResolutionSignatories = {
  snapshot: {
    ...validPreview.snapshot,
    sourceMode: 'Snapshot',
    lockedAtUtc: '2026-12-28T09:12:02Z',
    lockedBy: 'Dr. Approving HoPE',
  },
  warnings: [],
  blockingErrors: [],
  isValidForFinalization: true,
}

describe('Phase B0.6.4 — BAC Resolution Signatory Integration', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })

  describe('Committee selection (BacCommitteeSelectorField)', () => {
    it('auto-selects when exactly one active BAC committee exists (ignoring TWG/inactive)', async () => {
      vi.mocked(bacTwgApi.getCommittees).mockResolvedValueOnce([
        makeCommittee({ id: 'comm-bac-1', code: 'BAC-I', committeeType: 'BAC', isActive: true }),
        makeCommittee({ id: 'comm-twg-1', code: 'TWG-1', committeeType: 'TWG', isActive: true }),
        makeCommittee({ id: 'comm-bac-old', code: 'BAC-OLD', committeeType: 'BAC', isActive: false }),
      ])
      const onChange = vi.fn()

      render(
        <BacCommitteeSelectorField value={undefined} onChange={onChange} />,
        { wrapper: createWrapper() },
      )

      await waitFor(() => {
        expect(onChange).toHaveBeenCalledWith('comm-bac-1')
      })
      expect(screen.getByText('Auto-Selected')).toBeTruthy()
      expect(screen.getByText(/BAC-I — Bids and Awards Committee I/)).toBeTruthy()
      expect(screen.queryByText(/TWG-1/)).toBeNull()
    })

    it('requires explicit selection when multiple active BAC committees exist', async () => {
      vi.mocked(bacTwgApi.getCommittees).mockResolvedValueOnce([
        makeCommittee({ id: 'comm-bac-1', code: 'BAC-I', name: 'Bids and Awards Committee I' }),
        makeCommittee({ id: 'comm-bac-5', code: 'BAC-V', name: 'Bids and Awards Committee V' }),
      ])
      const onChange = vi.fn()

      render(
        <BacCommitteeSelectorField
          value={undefined}
          onChange={onChange}
          error="Please select the responsible BAC committee."
        />,
        { wrapper: createWrapper() },
      )

      const select = await screen.findByLabelText(/Responsible BAC Committee/i)
      expect(select.getAttribute('aria-required')).toBe('true')
      expect(select.getAttribute('aria-invalid')).toBe('true')
      expect(onChange).not.toHaveBeenCalled()
      expect(screen.getByText(/Selection Required \(2 Active BACs\)/)).toBeTruthy()
      expect(screen.getByRole('alert').textContent).toContain(
        'Please select the responsible BAC committee.',
      )

      fireEvent.change(select, { target: { value: 'comm-bac-5' } })
      expect(onChange).toHaveBeenCalledWith('comm-bac-5')
    })

    it('locks committee selection when Submitted or Approved', async () => {
      vi.mocked(bacTwgApi.getCommittees).mockResolvedValueOnce([
        makeCommittee({ id: 'comm-bac-1', code: 'BAC-I' }),
        makeCommittee({ id: 'comm-bac-5', code: 'BAC-V' }),
      ])

      expect(isBacCommitteeEditableStatus('Draft', null)).toBe(true)
      expect(isBacCommitteeEditableStatus('Returned', null)).toBe(true)
      expect(isBacCommitteeEditableStatus('Submitted', null)).toBe(false)
      expect(isBacCommitteeEditableStatus('Approved', null)).toBe(false)
      expect(isBacCommitteeEditableStatus('Draft', '2026-12-28T09:00:00Z')).toBe(false)

      render(
        <BacCommitteeSelectorField
          value="comm-bac-1"
          onChange={vi.fn()}
          disabled={true}
          lockedReason="Committee assignment is locked while Submitted."
        />,
        { wrapper: createWrapper() },
      )

      const select = (await screen.findByLabelText(/Responsible BAC Committee/i)) as HTMLSelectElement
      expect(select.disabled).toBe(true)
      expect(screen.getByText('Locked')).toBeTruthy()
      expect(
        screen.getByText('Committee assignment is locked while Submitted.'),
      ).toBeTruthy()
    })

    it('renders permission-denied state on HTTP 403', async () => {
      vi.mocked(bacTwgApi.getCommittees).mockRejectedValueOnce({
        response: { status: 403 },
      })

      render(
        <BacCommitteeSelectorField value={undefined} onChange={vi.fn()} />,
        { wrapper: createWrapper() },
      )

      expect(
        await screen.findByText(/Permission required to view BAC committees/i),
      ).toBeTruthy()
    })
  })

  describe('Signatory preview & immutable snapshot (BacResolutionSignatoriesCard)', () => {
    it('fetches and displays appointed BAC signatories, roles, and HoPE without hardcoded demo names', async () => {
      vi.mocked(api.get).mockResolvedValueOnce({
        data: { succeeded: true, data: validPreview },
      } as never)

      render(
        <BacResolutionSignatoriesCard
          resolutionId="res-001"
          resolutionNumber="BAC-RES-2026-001"
        />,
        { wrapper: createWrapper() },
      )

      expect(await screen.findByText('ATTY. JONATHAN S. OCHE')).toBeTruthy()
      expect(screen.getByText('ATTY. NIVRA LYN K. EMPIALES')).toBeTruthy()
      expect(screen.getByText('DR. ALEJANDRO V. DELA CRUZ')).toBeTruthy()
      expect(screen.getByText('Live Appointments Preview')).toBeTruthy()
      expect(screen.getByText('Ready for Approval')).toBeTruthy()
      expect(api.get).toHaveBeenCalledWith(
        '/api/bac/resolutions/res-001/signatories-preview',
        expect.any(Object),
      )
    })

    it('displays blocking validation errors when multiple committees exist and none is selected', async () => {
      render(
        <BacResolutionSignatoriesCard
          resolutionId="res-null"
          previewOverride={invalidMultiCommitteePreview}
        />,
        { wrapper: createWrapper() },
      )

      expect(screen.getByText('Action Required')).toBeTruthy()
      expect(screen.getByRole('alert').textContent).toMatch(
        /Multiple BAC committees \(2\) exist for this tenant/i,
      )
    })

    it('displays immutable locked snapshot metadata for approved resolutions', () => {
      render(
        <BacResolutionSignatoriesCard
          resolutionId="res-approved"
          resolutionNumber="BAC-RES-2026-002"
          previewOverride={lockedSnapshotPreview}
        />,
        { wrapper: createWrapper() },
      )

      expect(screen.getByText('Locked Signatory Snapshot')).toBeTruthy()
      expect(screen.getByText(/Immutable snapshot locked by Dr\. Approving HoPE/i)).toBeTruthy()
      expect(screen.getByText('ATTY. JONATHAN S. OCHE')).toBeTruthy()
    })

    it('renders permission-denied alert when preview endpoint returns 403', async () => {
      vi.mocked(api.get).mockRejectedValueOnce({
        response: { status: 403 },
      })

      render(
        <BacResolutionSignatoriesCard resolutionId="res-403" />,
        { wrapper: createWrapper() },
      )

      expect(
        await screen.findByText(/do not have permission to view the BAC signatory preview/i),
      ).toBeTruthy()
    })
  })

  describe('Resolution-specific approval & isolation', () => {
    it('calls POST /api/bac/resolutions/{resolutionId}/approve with remarks', async () => {
      vi.mocked(api.post).mockResolvedValueOnce({
        data: { succeeded: true, data: lockedSnapshotPreview.snapshot },
      } as never)

      const result = await approveSpecificBacResolutionRequest.fetcher({
        finalUrl: '/api/bac/resolutions/res-002/approve',
        payload: { remarks: 'Approved for award' },
      })

      expect(api.post).toHaveBeenCalledWith(
        '/api/bac/resolutions/res-002/approve',
        { remarks: 'Approved for award' },
      )
      expect(result.data.lockedBy).toBe('Dr. Approving HoPE')
    })

    it('disables approval in ApproveBacResolutionDialog when blocking validation errors exist', () => {
      render(
        <ApproveBacResolutionDialog
          open={true}
          onOpenChange={vi.fn()}
          bacResolutionId="res-blocked"
          resolutionNumber="BAC-RES-2026-003"
          signatoriesPreview={invalidMultiCommitteePreview}
          onApprove={vi.fn()}
        />,
        { wrapper: createWrapper() },
      )

      const approveBtn = screen.getByRole('button', {
        name: /Approve & Lock Signatories/i,
      }) as HTMLButtonElement
      expect(approveBtn.disabled).toBe(true)
      expect(
        screen.getByText(/Approval is blocked until signatory validation errors are resolved/i),
      ).toBeTruthy()
    })

    it('only allows approval when the selected resolution itself is Submitted and unlocked (never Draft/Returned/Approved)', () => {
      // Multi-resolution project where parent project is Submitted, containing mixed resolution states
      expect(
        canApproveBacResolution({
          id: 'res-001',
          status: 'Approved',
          signatoriesLockedAtUtc: '2026-12-28T09:00:00Z',
        }),
      ).toBe(false)
      expect(
        canApproveBacResolution({
          id: 'res-002',
          status: 'Submitted',
          signatoriesLockedAtUtc: null,
        }),
      ).toBe(true)
      expect(
        canApproveBacResolution({
          id: 'res-003',
          status: 'Draft',
          signatoriesLockedAtUtc: null,
        }),
      ).toBe(false)
      expect(
        canApproveBacResolution({
          id: 'res-004',
          status: 'Returned',
          signatoriesLockedAtUtc: null,
        }),
      ).toBe(false)
      expect(
        canApproveBacResolution({
          id: 'res-005',
          status: 'Submitted',
          signatoriesLockedAtUtc: '2026-12-28T09:00:00Z',
        }),
      ).toBe(false)
      expect(canApproveBacResolution(null)).toBe(false)
    })

    it('refreshes signatory preview automatically after updating BAC committee via useUpdateBacResolution', async () => {
      const bac5Preview: ResolvedBacResolutionSignatories = {
        ...validPreview,
        snapshot: {
          ...validPreview.snapshot,
          committeeId: 'comm-bac-5',
          committeeCode: 'BAC-V',
          committeeName: 'Bids and Awards Committee V',
          bacMembers: [
            {
              appointmentId: 'appt-bac5-1',
              fullName: 'ATTY. MICHELLE MARAVILLOSA-BACARRA',
              position: 'BAC V Chairperson',
              roleLabel: 'BAC V Chairperson',
              appointmentRole: 'Chairperson',
              order: 1,
            },
          ],
        },
      }

      vi.mocked(api.get)
        .mockResolvedValueOnce({ data: { succeeded: true, data: validPreview } } as never)
        .mockResolvedValueOnce({ data: { succeeded: true, data: bac5Preview } } as never)
      vi.mocked(api.put).mockResolvedValueOnce({
        data: { succeeded: true, data: { id: 'proj-1', bacCommitteeId: 'comm-bac-5' } },
      } as never)

      function CommitteeEditAndPreviewHarness() {
        const { mutateAsync } = useUpdateBacResolution()
        return (
          <div>
            <button
              type="button"
              onClick={() =>
                void mutateAsync({
                  pathParams: { id: 'proj-1' },
                  queryParams: {},
                  payload: { title: 'Updated', bacCommitteeId: 'comm-bac-5' },
                })
              }
            >
              Change Committee to BAC-V
            </button>
            <BacResolutionSignatoriesCard resolutionId="res-001" />
          </div>
        )
      }

      render(<CommitteeEditAndPreviewHarness />, { wrapper: createWrapper() })

      expect(await screen.findByText('ATTY. JONATHAN S. OCHE')).toBeTruthy()
      fireEvent.click(screen.getByRole('button', { name: /Change Committee to BAC-V/i }))

      expect(
        await screen.findByText('ATTY. MICHELLE MARAVILLOSA-BACARRA'),
      ).toBeTruthy()
      expect(api.get).toHaveBeenCalledTimes(2)
    })
  })
})
