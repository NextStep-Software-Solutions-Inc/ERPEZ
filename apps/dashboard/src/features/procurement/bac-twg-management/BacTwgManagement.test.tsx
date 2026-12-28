import React from 'react'
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { CommitteesPanel } from './components/CommitteesPanel'
import { AppointmentsPanel } from './components/AppointmentsPanel'
import { AppointmentVerificationPanel } from './components/AppointmentVerificationPanel'
import { BacTwgManagementPage } from './pages/BacTwgManagementPage'
import { RoutePermissionGuard } from '@/components/RoutePermissionGuard'
import { PERMISSIONS } from '@/constants/permissions'
import { bacTwgApi } from './api'
import {
  classifyVerificationResult,
  extractBacApiError,
  type BACAppointmentDto,
  type BACCommitteeDto,
} from './types'
import * as usePermissionsModule from '@/hooks/usePermissions'

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class ResizeObserver {
    observe() {}
    unobserve() {}
    disconnect() {}
  }
}

vi.mock('@/hooks/usePermissions', () => ({
  usePermissions: vi.fn(),
}))

vi.mock('@/auth/UnifiedAuthContext', () => ({
  useUnifiedAuth: () => ({
    tenantState: 'ready',
    tenantId: 'tenant-a',
    isAuthenticated: true,
  }),
}))

function renderWithQuery(ui: React.ReactElement) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  })
  return render(<QueryClientProvider client={queryClient}>{ui}</QueryClientProvider>)
}

const SAMPLE_COMMITTEE: BACCommitteeDto = {
  id: 'comm-1',
  tenantId: 'tenant-a',
  name: 'Goods & Services BAC',
  code: 'BAC-GOODS',
  committeeType: 'BAC',
  customClassification: 'Goods BAC',
  description: 'Primary procurement committee',
  isActive: true,
  activeAppointmentCount: 2,
  createdAt: '2026-01-01T00:00:00Z',
}

const SAMPLE_DRAFT_APPOINTMENT: BACAppointmentDto = {
  id: 'appt-1',
  tenantId: 'tenant-a',
  bacCommitteeId: 'comm-1',
  committeeName: 'Goods & Services BAC',
  officialName: 'Engr. Maria Clara Santos',
  officialPosition: 'Chief Administrative Officer',
  officeOrUnitName: 'Admin Division',
  appointmentRole: 'Chairperson',
  customRoleLabel: null,
  scope: 'CommitteeStanding',
  appointmentOrderNumber: 'SO-2026-001',
  appointmentDate: '2026-01-05',
  appointingAuthority: 'University President (HoPE)',
  effectiveFrom: '2026-01-10',
  effectiveTo: '2026-12-31',
  status: 'Draft',
  supportingDocumentFileId: 'file-100',
  userId: null,
  supersedesAppointmentId: null,
  supersededAtUtc: null,
  supersessionReason: null,
  revocationOrderNumber: null,
  revokedAtUtc: null,
  revocationReason: null,
  projectAssignments: [
    {
      id: 'assign-1',
      bacAppointmentId: 'appt-1',
      procurementProjectId: 'proj-1',
      effectiveFrom: '2026-02-01',
      effectiveTo: '2026-12-31',
      remarks: 'Lead evaluator',
      isActive: true,
    },
  ],
  createdAt: '2026-01-05T00:00:00Z',
}

describe('Phase B0.5 — BAC & TWG Management UI', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
  })

  // ── 1 & 2: Committee listing, creation, editing, and duplicate-code validation ──

  it('lists committees, creates a new committee, validates duplicate codes, and edits details', async () => {
    vi.spyOn(bacTwgApi, 'getCommittees').mockResolvedValue([SAMPLE_COMMITTEE])
    const createSpy = vi.spyOn(bacTwgApi, 'createCommittee').mockResolvedValue({
      ...SAMPLE_COMMITTEE,
      id: 'comm-2',
      name: 'IT TWG',
      code: 'TWG-IT',
      committeeType: 'TWG',
    })
    const updateSpy = vi.spyOn(bacTwgApi, 'updateCommittee').mockResolvedValue({
      ...SAMPLE_COMMITTEE,
      name: 'Updated Goods BAC',
    })

    renderWithQuery(<CommitteesPanel canManage={true} />)

    expect(await screen.findByText('Goods & Services BAC')).toBeDefined()
    expect(screen.getByText('BAC-GOODS')).toBeDefined()

    // Duplicate code client-side check prevents duplicate submission
    fireEvent.click(screen.getByRole('button', { name: /create committee/i }))
    fireEvent.change(screen.getByLabelText(/committee name/i), { target: { value: 'Dup BAC' } })
    fireEvent.change(screen.getByLabelText(/committee code/i), { target: { value: 'bac-goods' } })
    fireEvent.submit(screen.getByLabelText(/committee name/i).closest('form')!)

    expect(
      await screen.findByText(/already exists in this tenant/i),
    ).toBeDefined()
    expect(createSpy).not.toHaveBeenCalled()

    // Valid creation
    fireEvent.change(screen.getByLabelText(/committee name/i), { target: { value: 'IT TWG' } })
    fireEvent.change(screen.getByLabelText(/committee code/i), { target: { value: 'twg-it' } })
    fireEvent.change(screen.getByLabelText(/committee type/i), { target: { value: 'TWG' } })
    fireEvent.submit(screen.getByLabelText(/committee name/i).closest('form')!)

    await waitFor(() => {
      expect(createSpy).toHaveBeenCalledWith(
        expect.objectContaining({ name: 'IT TWG', code: 'TWG-IT', committeeType: 'TWG' }),
      )
    })

    // Edit existing committee
    fireEvent.click(screen.getByRole('button', { name: /edit goods & services bac/i }))
    fireEvent.change(screen.getByLabelText(/committee name/i), {
      target: { value: 'Updated Goods BAC' },
    })
    fireEvent.submit(screen.getByLabelText(/committee name/i).closest('form')!)

    await waitFor(() => {
      expect(updateSpy).toHaveBeenCalledWith(
        'comm-1',
        expect.objectContaining({ name: 'Updated Goods BAC', isActive: true }),
      )
    })
  })

  // ── 3, 4, 5, 6, 7 & 11: Appointment creation, upload, activation, link/unlink, supersede, revoke, history, assignments & download ──

  it('creates Draft appointment with document upload, activates, links/unlinks user, views history, manages project assignments, and downloads document', async () => {
    vi.spyOn(bacTwgApi, 'getCommittees').mockResolvedValue([SAMPLE_COMMITTEE])
    vi.spyOn(bacTwgApi, 'getAppointments').mockResolvedValue([SAMPLE_DRAFT_APPOINTMENT])
    vi.spyOn(bacTwgApi, 'getAppointmentById').mockResolvedValue(SAMPLE_DRAFT_APPOINTMENT)
    vi.spyOn(bacTwgApi, 'getAppointmentHistory').mockResolvedValue([
      { ...SAMPLE_DRAFT_APPOINTMENT, id: 'appt-0', appointmentOrderNumber: 'SO-2025-001', status: 'Replaced', supersessionReason: 'Annual reconstitution' },
      SAMPLE_DRAFT_APPOINTMENT,
    ])
    vi.spyOn(bacTwgApi, 'getProcurementProjects').mockResolvedValue([
      { id: 'proj-1', title: 'Server Upgrade', contractNo: 'PRJ-01', status: 'Active' },
      { id: 'proj-2', title: 'Network Cabling', contractNo: 'PRJ-02', status: 'Active' },
    ])
    vi.spyOn(bacTwgApi, 'getErpUsers').mockResolvedValue({
      users: [
        { id: 'user-1', fullName: 'Juan Dela Cruz', username: 'jdelacruz', email: 'j@gov.ph', officeName: 'Admin', isActive: true },
      ],
      directoryUnavailable: false,
    })

    const uploadSpy = vi.spyOn(bacTwgApi, 'uploadSupportingDocument').mockResolvedValue('file-new-1')
    const createSpy = vi.spyOn(bacTwgApi, 'createAppointment').mockResolvedValue(SAMPLE_DRAFT_APPOINTMENT)
    const activateSpy = vi.spyOn(bacTwgApi, 'activateAppointment').mockResolvedValue({
      ...SAMPLE_DRAFT_APPOINTMENT,
      status: 'Active',
    })
    const linkSpy = vi.spyOn(bacTwgApi, 'linkAppointmentUser').mockResolvedValue({
      ...SAMPLE_DRAFT_APPOINTMENT,
      userId: 'user-1',
    })
    const assignSpy = vi.spyOn(bacTwgApi, 'assignProject').mockRejectedValueOnce({
      response: { status: 409, data: { message: 'An active project assignment already exists.' } },
    })
    const removeAssignSpy = vi.spyOn(bacTwgApi, 'removeProjectAssignment').mockResolvedValue(true)
    const downloadSpy = vi.spyOn(bacTwgApi, 'downloadSupportingDocument').mockResolvedValue({
      blob: new Blob(['%PDF-1.4'], { type: 'application/pdf' }),
      fileName: 'SO-2026-001.pdf',
    })

    // Stub object URL for jsdom download
    const origCreateObjectUrl = URL.createObjectURL
    const origRevokeObjectUrl = URL.revokeObjectURL
    URL.createObjectURL = vi.fn(() => 'blob:mock-url')
    URL.revokeObjectURL = vi.fn()

    try {
      renderWithQuery(<AppointmentsPanel canManage={true} canViewUsers={true} />)

      expect(await screen.findByText('Engr. Maria Clara Santos')).toBeDefined()

      // Create appointment with supporting document upload
      fireEvent.click(screen.getByRole('button', { name: /create appointment/i }))
      fireEvent.change(screen.getByLabelText(/active committee/i), { target: { value: 'comm-1' } })
      fireEvent.change(screen.getByLabelText(/official name/i), { target: { value: 'Dr. Jose Rizal' } })
      fireEvent.change(screen.getByLabelText(/appointment order number/i), { target: { value: 'SO-2026-099' } })
      fireEvent.change(screen.getByLabelText(/appointing authority/i), { target: { value: 'HoPE' } })

      const fileInput = screen.getByLabelText(/supporting appointment order document/i) as HTMLInputElement
      const pdfFile = new File(['%PDF-1.4'], 'order.pdf', { type: 'application/pdf' })
      fireEvent.change(fileInput, { target: { files: [pdfFile] } })

      await waitFor(() => expect(uploadSpy).toHaveBeenCalledWith(pdfFile))

      fireEvent.submit(screen.getByLabelText(/official name/i).closest('form')!)
      await waitFor(() => {
        expect(createSpy).toHaveBeenCalledWith(
          expect.objectContaining({
            officialName: 'Dr. Jose Rizal',
            appointmentOrderNumber: 'SO-2026-099',
            supportingDocumentFileId: 'file-new-1',
          }),
        )
      })

      // Detail modal opened -> test download, activate, link user
      expect(await screen.findByRole('button', { name: /download order/i })).toBeDefined()
      fireEvent.click(screen.getByRole('button', { name: /download order/i }))
      await waitFor(() => expect(downloadSpy).toHaveBeenCalledWith('file-100'))

      // Activate Draft appointment
      fireEvent.click(screen.getByRole('button', { name: /activate appointment/i }))
      fireEvent.click(await screen.findByRole('button', { name: /confirm activation/i }))
      await waitFor(() => expect(activateSpy).toHaveBeenCalledWith('appt-1'))

      // Link ERP user
      fireEvent.click(screen.getByRole('button', { name: /link erp user/i }))
      fireEvent.change(await screen.findByLabelText(/^erp user \*/i), { target: { value: 'user-1' } })
      fireEvent.click(screen.getByRole('button', { name: /^link user$/i }))
      await waitFor(() => expect(linkSpy).toHaveBeenCalledWith('appt-1', 'user-1'))

      // Open Project Assignments tab -> test 409 duplicate handling & removal
      const assignmentsTab = screen.getByRole('tab', { name: /project assignments/i })
      fireEvent.mouseDown(assignmentsTab)
      fireEvent.click(assignmentsTab)
      expect(await screen.findByText(/committee appointment vs\. project assignment/i)).toBeDefined()

      fireEvent.change(screen.getByLabelText(/^project \*/i), { target: { value: 'proj-1' } })
      fireEvent.click(screen.getByRole('button', { name: /add project assignment/i }))
      expect(await screen.findByText(/already exists/i)).toBeDefined()
      expect(assignSpy).toHaveBeenCalled()

      fireEvent.click(screen.getByRole('button', { name: /remove assignment assign-1/i }))
      fireEvent.click(await screen.findByRole('button', { name: /remove assignment/i }))
      await waitFor(() => expect(removeAssignSpy).toHaveBeenCalledWith('appt-1', 'assign-1'))
    } finally {
      URL.createObjectURL = origCreateObjectUrl
      URL.revokeObjectURL = origRevokeObjectUrl
    }
  }, 15000)

  it('supports supersession, revocation, and unlink ERP user with confirmation', async () => {
    const activeLinked: BACAppointmentDto = {
      ...SAMPLE_DRAFT_APPOINTMENT,
      status: 'Active',
      userId: 'user-1',
    }
    vi.spyOn(bacTwgApi, 'getCommittees').mockResolvedValue([SAMPLE_COMMITTEE])
    vi.spyOn(bacTwgApi, 'getAppointments').mockResolvedValue([activeLinked])
    vi.spyOn(bacTwgApi, 'getAppointmentById').mockImplementation(async (id) => ({
      ...activeLinked,
      id,
    }))
    vi.spyOn(bacTwgApi, 'getAppointmentHistory').mockResolvedValue([activeLinked])
    vi.spyOn(bacTwgApi, 'getProcurementProjects').mockResolvedValue([])
    vi.spyOn(bacTwgApi, 'getErpUsers').mockResolvedValue({ users: [], directoryUnavailable: true })

    const unlinkSpy = vi.spyOn(bacTwgApi, 'unlinkAppointmentUser').mockResolvedValue({
      ...activeLinked,
      userId: null,
    })
    const revokeSpy = vi.spyOn(bacTwgApi, 'revokeAppointment').mockResolvedValue({
      ...activeLinked,
      status: 'Revoked',
      revocationReason: 'Reassigned',
    })
    const supersedeSpy = vi.spyOn(bacTwgApi, 'supersedeAppointment').mockResolvedValue({
      ...activeLinked,
      id: 'appt-2',
      appointmentOrderNumber: 'SO-2026-012',
      supersedesAppointmentId: 'appt-1',
    })

    renderWithQuery(<AppointmentsPanel canManage={true} />)

    fireEvent.click(await screen.findByRole('button', { name: /manage/i }))

    // Unlink user
    fireEvent.click(await screen.findByRole('button', { name: /unlink erp user/i }))
    fireEvent.click(await screen.findByRole('button', { name: /unlink account/i }))
    await waitFor(() => expect(unlinkSpy).toHaveBeenCalledWith('appt-1'))

    // Supersede
    fireEvent.click(screen.getByRole('button', { name: /^supersede$/i }))
    fireEvent.change(await screen.findByLabelText(/supersession reason/i), {
      target: { value: 'Annual BAC reconstitution' },
    })
    fireEvent.change(screen.getByLabelText(/new appointment order number/i), {
      target: { value: 'SO-2026-012' },
    })
    fireEvent.click(screen.getByRole('button', { name: /confirm supersession/i }))
    await waitFor(() =>
      expect(supersedeSpy).toHaveBeenCalledWith(
        'appt-1',
        expect.objectContaining({
          appointmentOrderNumber: 'SO-2026-012',
          reason: 'Annual BAC reconstitution',
        }),
      ),
    )

    // After supersede, UI switches to History tab automatically; verify history rendered, then switch back to Overview to test Revoke
    expect(await screen.findByText(/complete supersession chain preserved/i)).toBeDefined()
    const overviewTab = screen.getByRole('tab', { name: /overview/i })
    fireEvent.mouseDown(overviewTab)
    fireEvent.click(overviewTab)

    // Revoke
    fireEvent.click(await screen.findByRole('button', { name: /^revoke$/i }))
    fireEvent.change(await screen.findByLabelText(/revocation reason/i), {
      target: { value: 'Reassigned to regional office' },
    })
    fireEvent.click(screen.getByRole('button', { name: /confirm revocation/i }))
    await waitFor(() =>
      expect(revokeSpy).toHaveBeenCalledWith(
        'appt-2',
        expect.objectContaining({ reason: 'Reassigned to regional office' }),
      ),
    )
  })

  // ── 8: Appointment Verification ──

  it('displays verified and denied appointment verification outcomes clearly', async () => {
    vi.spyOn(bacTwgApi, 'getProcurementProjects').mockResolvedValue([])
    const verifySpy = vi
      .spyOn(bacTwgApi, 'verifyMyAppointment')
      .mockResolvedValueOnce({
        isVerified: true,
        matchedAppointmentId: 'appt-1',
        matchedCommitteeId: 'comm-1',
        officialName: 'Engr. Maria Clara Santos',
        appointmentRole: 'Chairperson',
        reason: null,
      })
      .mockResolvedValueOnce({
        isVerified: false,
        reason: 'Official appointment does not have an active project assignment for the target procurement project.',
      })

    renderWithQuery(<AppointmentVerificationPanel />)

    fireEvent.click(screen.getByRole('button', { name: /run verification/i }))
    expect(await screen.findByText('Valid Official Appointment')).toBeDefined()
    expect(screen.getByText('Engr. Maria Clara Santos')).toBeDefined()

    fireEvent.click(screen.getByRole('button', { name: /run verification/i }))
    expect(await screen.findByText('Missing Project Assignment')).toBeDefined()
    expect(verifySpy).toHaveBeenCalledTimes(2)

    expect(
      classifyVerificationResult({
        isVerified: false,
        reason: 'No active, effective-dated official BAC/TWG appointment covers the requested date.',
      }),
    ).toBe('expired')
    expect(
      classifyVerificationResult({
        isVerified: false,
        reason: 'Appointment was revoked.',
      }),
    ).toBe('revoked_or_superseded')
    expect(
      classifyVerificationResult({
        isVerified: false,
        reason: 'No official BAC/TWG appointment is linked to this user in the active tenant.',
      }),
    ).toBe('no_appointment')
  })

  // ── 9: Unauthorized-user behavior ──

  it('blocks unauthorized users via RoutePermissionGuard and hides management actions when canManage is false', async () => {
    const unauthorizedPermissions: ReturnType<typeof usePermissionsModule.usePermissions> = {
      permissions: ['procurement.pr.create'],
      isSuperAdmin: false,
      status: 'success',
      isLoading: false,
      isLoaded: true,
      isError: false,
      hasPermission: () => false,
      hasAnyPermission: () => false,
      hasAllPermissions: () => false,
      refetch: vi.fn() as ReturnType<typeof usePermissionsModule.usePermissions>['refetch'],
    }
    vi.spyOn(usePermissionsModule, 'usePermissions').mockReturnValue(unauthorizedPermissions)

    render(
      <RoutePermissionGuard
        permission={PERMISSIONS.Procurement.Bac.Manage}
        message="You do not have permission to access BAC & TWG Management."
      >
        <div>Protected BAC Content</div>
      </RoutePermissionGuard>,
    )

    expect(screen.getByText('Access Denied')).toBeDefined()
    expect(screen.queryByText('Protected BAC Content')).toBeNull()

    vi.spyOn(bacTwgApi, 'getCommittees').mockResolvedValue([SAMPLE_COMMITTEE])
    renderWithQuery(<CommitteesPanel canManage={false} />)
    expect(await screen.findByText('Goods & Services BAC')).toBeDefined()
    expect(screen.queryByRole('button', { name: /create committee/i })).toBeNull()
    expect(screen.queryByRole('button', { name: /edit goods/i })).toBeNull()
  })

  // ── B0.5b H2: Permission-gated /users lookup & manual GUID fallback ──

  it('skips /users lookup for non-admin BAC managers and allows manual ERP User GUID linkage', async () => {
    vi.spyOn(bacTwgApi, 'getCommittees').mockResolvedValue([SAMPLE_COMMITTEE])
    vi.spyOn(bacTwgApi, 'getAppointments').mockResolvedValue([SAMPLE_DRAFT_APPOINTMENT])
    vi.spyOn(bacTwgApi, 'getAppointmentById').mockResolvedValue(SAMPLE_DRAFT_APPOINTMENT)
    vi.spyOn(bacTwgApi, 'getProcurementProjects').mockResolvedValue([])
    const getUsersSpy = vi.spyOn(bacTwgApi, 'getErpUsers')
    const linkSpy = vi.spyOn(bacTwgApi, 'linkAppointmentUser').mockResolvedValue({
      ...SAMPLE_DRAFT_APPOINTMENT,
      userId: '11111111-2222-3333-4444-555555555555',
    })

    renderWithQuery(<AppointmentsPanel canManage={true} canViewUsers={false} />)

    expect(await screen.findByText('Engr. Maria Clara Santos')).toBeDefined()
    expect(getUsersSpy).not.toHaveBeenCalled()

    fireEvent.click(screen.getByRole('button', { name: /manage/i }))
    fireEvent.click(await screen.findByRole('button', { name: /link erp user/i }))
    const guidInput = await screen.findByPlaceholderText(/enter tenant erp user guid/i)
    fireEvent.change(guidInput, { target: { value: '11111111-2222-3333-4444-555555555555' } })
    fireEvent.click(screen.getByRole('button', { name: /^link user$/i }))

    await waitFor(() =>
      expect(linkSpy).toHaveBeenCalledWith('appt-1', '11111111-2222-3333-4444-555555555555'),
    )
  })

  // ── B0.5b M1: Abandoned temporary upload cleanup on dialog cancel ──

  it('cleans up unsubmitted temporary document upload when Create dialog is cancelled', async () => {
    vi.spyOn(bacTwgApi, 'getCommittees').mockResolvedValue([SAMPLE_COMMITTEE])
    vi.spyOn(bacTwgApi, 'getAppointments').mockResolvedValue([])
    vi.spyOn(bacTwgApi, 'getProcurementProjects').mockResolvedValue([])
    vi.spyOn(bacTwgApi, 'uploadSupportingDocument').mockResolvedValue('temp-abandoned-1')
    const deleteTempSpy = vi
      .spyOn(bacTwgApi, 'deleteTempSupportingDocument')
      .mockResolvedValue(true)

    renderWithQuery(<AppointmentsPanel canManage={true} canViewUsers={false} />)

    fireEvent.click(await screen.findByRole('button', { name: /create appointment/i }))
    const fileInput = screen.getByLabelText(/supporting appointment order document/i)
    const pdfFile = new File(['%PDF-1.4'], 'abandoned.pdf', { type: 'application/pdf' })
    fireEvent.change(fileInput, { target: { files: [pdfFile] } })

    expect(await screen.findByText('abandoned.pdf')).toBeDefined()

    fireEvent.click(screen.getByRole('button', { name: /^cancel$/i }))
    await waitFor(() => expect(deleteTempSpy).toHaveBeenCalledTimes(1))
    expect(deleteTempSpy).toHaveBeenCalledWith('temp-abandoned-1')
  })

  // ── B0.5b M2: Lifted committee filter allows re-selecting same committee after reset ──

  it('re-applies the same committee filter from Committees tab after resetting to All committees', async () => {
    const bacPermissions: ReturnType<typeof usePermissionsModule.usePermissions> = {
      permissions: [PERMISSIONS.Procurement.Bac.Manage],
      isSuperAdmin: false,
      status: 'success',
      isLoading: false,
      isLoaded: true,
      isError: false,
      hasPermission: (p: string) => p === PERMISSIONS.Procurement.Bac.Manage,
      hasAnyPermission: (ps: readonly string[]) => ps.includes(PERMISSIONS.Procurement.Bac.Manage),
      hasAllPermissions: (ps: readonly string[]) =>
        ps.every((p) => p === PERMISSIONS.Procurement.Bac.Manage),
      refetch: vi.fn() as ReturnType<typeof usePermissionsModule.usePermissions>['refetch'],
    }
    vi.spyOn(usePermissionsModule, 'usePermissions').mockReturnValue(bacPermissions)
    vi.spyOn(bacTwgApi, 'getCommittees').mockResolvedValue([SAMPLE_COMMITTEE])
    vi.spyOn(bacTwgApi, 'getAppointments').mockResolvedValue([])
    vi.spyOn(bacTwgApi, 'getProcurementProjects').mockResolvedValue([])

    renderWithQuery(<BacTwgManagementPage />)

    // First click: Committees -> Appointments for comm-1
    fireEvent.click(await screen.findByRole('button', { name: /^appointments$/i }))
    const filterSelect = (await screen.findByLabelText(/filter by committee/i)) as HTMLSelectElement
    expect(filterSelect.value).toBe('comm-1')

    // Reset filter to All committees
    fireEvent.change(filterSelect, { target: { value: '' } })
    expect(filterSelect.value).toBe('')

    // Switch back to Committees tab and click Appointments for comm-1 again
    const committeesTab = screen.getByRole('tab', { name: /committees/i })
    fireEvent.mouseDown(committeesTab)
    fireEvent.click(committeesTab)
    fireEvent.click(await screen.findByRole('button', { name: /^appointments$/i }))

    const filterSelectAgain = (await screen.findByLabelText(
      /filter by committee/i,
    )) as HTMLSelectElement
    expect(filterSelectAgain.value).toBe('comm-1')
  })

  // ── 10: API validation, forbidden, and concurrency conflict error handling ──

  it('classifies HTTP 401, 403, 404, 409 concurrency, and 400 validation errors accurately', () => {
    expect(extractBacApiError({ response: { status: 401 } }).kind).toBe('unauthorized')
    expect(extractBacApiError({ response: { status: 403 } }).kind).toBe('forbidden')
    expect(extractBacApiError({ response: { status: 404 } }).kind).toBe('not_found')
    expect(
      extractBacApiError({
        response: { status: 409, data: { message: 'Record modified concurrently.' } },
      }),
    ).toEqual({
      status: 409,
      kind: 'conflict',
      message: 'Record modified concurrently.',
    })
    expect(
      extractBacApiError({
        response: { status: 400, data: { errors: { Reason: ['Reason is required.'] } } },
      }),
    ).toEqual({
      status: 400,
      kind: 'validation',
      message: 'Reason is required.',
    })
  })
})
