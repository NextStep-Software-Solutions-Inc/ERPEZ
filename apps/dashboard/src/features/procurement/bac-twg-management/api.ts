import api from '@/services/api'
import type {
  BACAppointmentDto,
  BACAppointmentStatus,
  BACCommitteeDto,
  BACProjectAssignmentDto,
  BacAppointmentVerificationResult,
  CreateBACAppointmentRequest,
  CreateBACCommitteeRequest,
  CreateBACProjectAssignmentRequest,
  ErpUserOption,
  ProcurementProjectOption,
  RevokeBACAppointmentRequest,
  SupersedeBACAppointmentRequest,
  UpdateBACCommitteeRequest,
} from './types'

interface ApiEnvelope<T> {
  succeeded: boolean
  message?: string
  data: T
}

function unwrap<T>(payload: ApiEnvelope<T> | T): T {
  if (payload && typeof payload === 'object' && 'data' in payload) {
    return (payload as ApiEnvelope<T>).data
  }
  return payload as T
}

export const bacTwgApi = {
  // ── Committees ──────────────────────────────────────────────────────────
  async getCommittees(activeOnly = false): Promise<BACCommitteeDto[]> {
    const res = await api.get<ApiEnvelope<BACCommitteeDto[]>>('/api/bac/committees', {
      params: { activeOnly },
    })
    return unwrap(res.data) ?? []
  },

  async getCommitteeById(id: string): Promise<BACCommitteeDto> {
    const res = await api.get<ApiEnvelope<BACCommitteeDto>>(`/api/bac/committees/${id}`)
    return unwrap(res.data)
  },

  async createCommittee(payload: CreateBACCommitteeRequest): Promise<BACCommitteeDto> {
    const res = await api.post<ApiEnvelope<BACCommitteeDto>>('/api/bac/committees', payload)
    return unwrap(res.data)
  },

  async updateCommittee(id: string, payload: UpdateBACCommitteeRequest): Promise<BACCommitteeDto> {
    const res = await api.put<ApiEnvelope<BACCommitteeDto>>(`/api/bac/committees/${id}`, payload)
    return unwrap(res.data)
  },

  // ── Appointments ────────────────────────────────────────────────────────
  async getAppointments(filters?: {
    committeeId?: string
    status?: BACAppointmentStatus
    userId?: string
    asOfDate?: string
  }): Promise<BACAppointmentDto[]> {
    const params: Record<string, string> = {}
    if (filters?.committeeId) params.committeeId = filters.committeeId
    if (filters?.status) params.status = filters.status
    if (filters?.userId) params.userId = filters.userId
    if (filters?.asOfDate) params.asOfDate = filters.asOfDate

    const res = await api.get<ApiEnvelope<BACAppointmentDto[]>>('/api/bac/appointments', {
      params,
    })
    return unwrap(res.data) ?? []
  },

  async getAppointmentById(id: string): Promise<BACAppointmentDto> {
    const res = await api.get<ApiEnvelope<BACAppointmentDto>>(`/api/bac/appointments/${id}`)
    return unwrap(res.data)
  },

  async getAppointmentHistory(id: string): Promise<BACAppointmentDto[]> {
    const res = await api.get<ApiEnvelope<BACAppointmentDto[]>>(`/api/bac/appointments/${id}/history`)
    return unwrap(res.data) ?? []
  },

  async createAppointment(payload: CreateBACAppointmentRequest): Promise<BACAppointmentDto> {
    const res = await api.post<ApiEnvelope<BACAppointmentDto>>('/api/bac/appointments', payload)
    return unwrap(res.data)
  },

  async activateAppointment(id: string): Promise<BACAppointmentDto> {
    const res = await api.post<ApiEnvelope<BACAppointmentDto>>(`/api/bac/appointments/${id}/activate`)
    return unwrap(res.data)
  },

  async linkAppointmentUser(id: string, userId: string): Promise<BACAppointmentDto> {
    const res = await api.post<ApiEnvelope<BACAppointmentDto>>(`/api/bac/appointments/${id}/link-user`, {
      userId,
    })
    return unwrap(res.data)
  },

  async unlinkAppointmentUser(id: string): Promise<BACAppointmentDto> {
    const res = await api.post<ApiEnvelope<BACAppointmentDto>>(`/api/bac/appointments/${id}/unlink-user`)
    return unwrap(res.data)
  },

  async supersedeAppointment(
    id: string,
    payload: SupersedeBACAppointmentRequest,
  ): Promise<BACAppointmentDto> {
    const res = await api.post<ApiEnvelope<BACAppointmentDto>>(
      `/api/bac/appointments/${id}/supersede`,
      payload,
    )
    return unwrap(res.data)
  },

  async revokeAppointment(
    id: string,
    payload: RevokeBACAppointmentRequest,
  ): Promise<BACAppointmentDto> {
    const res = await api.post<ApiEnvelope<BACAppointmentDto>>(
      `/api/bac/appointments/${id}/revoke`,
      payload,
    )
    return unwrap(res.data)
  },

  // ── Project Assignments ─────────────────────────────────────────────────
  async assignProject(
    appointmentId: string,
    payload: CreateBACProjectAssignmentRequest,
  ): Promise<BACProjectAssignmentDto> {
    const res = await api.post<ApiEnvelope<BACProjectAssignmentDto>>(
      `/api/bac/appointments/${appointmentId}/project-assignments`,
      payload,
    )
    return unwrap(res.data)
  },

  async removeProjectAssignment(appointmentId: string, assignmentId: string): Promise<boolean> {
    const res = await api.delete<ApiEnvelope<boolean>>(
      `/api/bac/appointments/${appointmentId}/project-assignments/${assignmentId}`,
    )
    return unwrap(res.data)
  },

  // ── Verification ────────────────────────────────────────────────────────
  async verifyMyAppointment(params?: {
    procurementProjectId?: string
    requireProjectAssignment?: boolean
    asOfDate?: string
  }): Promise<BacAppointmentVerificationResult> {
    const query: Record<string, string | boolean> = {}
    if (params?.procurementProjectId) query.procurementProjectId = params.procurementProjectId
    if (params?.requireProjectAssignment) query.requireProjectAssignment = true
    if (params?.asOfDate) query.asOfDate = params.asOfDate

    const res = await api.get<ApiEnvelope<BacAppointmentVerificationResult>>(
      '/api/bac/appointments/verify',
      { params: query },
    )
    return unwrap(res.data)
  },

  // ── Centralized File Registry (No raw SAS/blob URLs, no localStorage) ───
  async uploadSupportingDocument(file: File): Promise<string> {
    const formData = new FormData()
    formData.append('file', file)
    const res = await api.post<ApiEnvelope<string>>('/files/upload', formData, {
      headers: { 'Content-Type': 'multipart/form-data' },
    })
    return unwrap(res.data)
  },

  async deleteTempSupportingDocument(fileId: string): Promise<boolean> {
    const res = await api.delete<ApiEnvelope<boolean>>(`/files/temp/${fileId}`)
    return unwrap(res.data)
  },

  async downloadSupportingDocument(fileId: string): Promise<{ blob: Blob; fileName: string }> {
    const res = await api.get<Blob>(`/files/download/${fileId}`, {
      responseType: 'blob',
    })
    const disposition = String(res.headers?.['content-disposition'] || '')
    const match = disposition.match(/filename\*?=(?:UTF-8''|")?([^";\n]+)/i)
    const fileName = match?.[1] ? decodeURIComponent(match[1].replace(/"/g, '')) : `appointment-${fileId}.pdf`
    return { blob: res.data, fileName }
  },

  // ── Existing Lookups (Permission-gated & x-skip-toast defense-in-depth) ─
  async getProcurementProjects(): Promise<ProcurementProjectOption[]> {
    interface RawProcurementProjectItem {
      id?: string
      title?: string
      name?: string
      contractNo?: string | null
      status?: string | null
    }

    const res = await api.get<ApiEnvelope<RawProcurementProjectItem[]> | RawProcurementProjectItem[]>(
      '/bac/projects',
      { params: { page: 1, pageSize: 200 } },
    )
    const raw = Array.isArray(res.data)
      ? res.data
      : Array.isArray(res.data?.data)
        ? res.data.data
        : []

    return raw
      .filter((p): p is RawProcurementProjectItem & { id: string } => Boolean(p.id))
      .map((p) => ({
        id: p.id,
        title: p.title || p.name || 'Untitled Project',
        contractNo: p.contractNo ?? null,
        status: p.status ?? null,
      }))
  },

  async getErpUsers(): Promise<{ users: ErpUserOption[]; directoryUnavailable: boolean }> {
    interface RawErpUserItem {
      id?: string
      fullName?: string
      firstName?: string
      lastName?: string
      username?: string
      email?: string
      officeName?: string | null
      isActive?: boolean
    }

    try {
      const res = await api.get<ApiEnvelope<RawErpUserItem[]> | RawErpUserItem[]>('/users', {
        params: { page: 1, pageSize: 200 },
        headers: { 'x-skip-toast': 'true' },
      })
      const raw = Array.isArray(res.data)
        ? res.data
        : Array.isArray(res.data?.data)
          ? res.data.data
          : []

      const users = raw
        .filter((u): u is RawErpUserItem & { id: string } => Boolean(u.id))
        .map((u) => ({
          id: u.id,
          fullName:
            u.fullName ||
            `${u.firstName ?? ''} ${u.lastName ?? ''}`.trim() ||
            u.username ||
            'Unnamed User',
          username: u.username ?? '',
          email: u.email ?? '',
          officeName: u.officeName ?? null,
          isActive: u.isActive !== false,
        }))

      return { users, directoryUnavailable: false }
    } catch (err: unknown) {
      const status = (err as { response?: { status?: number } })?.response?.status
      if (status === 401 || status === 403) {
        return { users: [], directoryUnavailable: true }
      }
      throw err
    }
  },
}
