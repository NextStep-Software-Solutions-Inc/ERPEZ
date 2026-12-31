export type BACCommitteeType = 'BAC' | 'TWG' | 'Secretariat' | 'Other'

export type BACAppointmentRole =
  | 'Chairperson'
  | 'ViceChairperson'
  | 'RegularMember'
  | 'ProvisionalMember'
  | 'AlternateMember'
  | 'SecretariatHead'
  | 'SecretariatMember'
  | 'TWGChairperson'
  | 'TWGMember'
  | 'OtherAuthorizedRole'

export type BACAppointmentScope = 'CommitteeStanding' | 'ProjectSpecific'

export type BACAppointmentStatus = 'Draft' | 'Active' | 'Expired' | 'Replaced' | 'Revoked'

export const BAC_COMMITTEE_TYPE_LABELS: Record<BACCommitteeType, string> = {
  BAC: 'Bids and Awards Committee (BAC)',
  TWG: 'Technical Working Group (TWG)',
  Secretariat: 'BAC Secretariat',
  Other: 'Other Authorized Committee',
}

export const BAC_APPOINTMENT_ROLE_LABELS: Record<BACAppointmentRole, string> = {
  Chairperson: 'Chairperson',
  ViceChairperson: 'Vice Chairperson',
  RegularMember: 'Regular Member',
  ProvisionalMember: 'Provisional Member',
  AlternateMember: 'Alternate Member',
  SecretariatHead: 'Secretariat Head',
  SecretariatMember: 'Secretariat Member',
  TWGChairperson: 'TWG Chairperson',
  TWGMember: 'TWG Member',
  OtherAuthorizedRole: 'Other Authorized Role',
}

export const BAC_APPOINTMENT_SCOPE_LABELS: Record<BACAppointmentScope, string> = {
  CommitteeStanding: 'Committee Standing',
  ProjectSpecific: 'Project-Specific',
}

export interface BACCommitteeDto {
  id: string
  tenantId: string
  name: string
  code: string
  committeeType: BACCommitteeType
  customClassification?: string | null
  description?: string | null
  isActive: boolean
  activeAppointmentCount: number
  createdAt: string
}

export interface CreateBACCommitteeRequest {
  name: string
  code: string
  committeeType: BACCommitteeType
  customClassification?: string | null
  description?: string | null
}

export interface UpdateBACCommitteeRequest {
  name: string
  committeeType: BACCommitteeType
  customClassification?: string | null
  description?: string | null
  isActive: boolean
}

export interface BACProjectAssignmentDto {
  id: string
  bacAppointmentId: string
  procurementProjectId: string
  effectiveFrom: string
  effectiveTo?: string | null
  remarks?: string | null
  isActive: boolean
}

export interface BACAppointmentDto {
  id: string
  tenantId: string
  bacCommitteeId: string
  committeeName?: string | null
  officialName: string
  officialPosition?: string | null
  officeOrUnitName?: string | null
  appointmentRole: BACAppointmentRole
  customRoleLabel?: string | null
  scope: BACAppointmentScope
  appointmentOrderNumber: string
  appointmentDate: string
  appointingAuthority: string
  effectiveFrom: string
  effectiveTo?: string | null
  status: BACAppointmentStatus
  supportingDocumentFileId?: string | null
  userId?: string | null
  supersedesAppointmentId?: string | null
  supersededAtUtc?: string | null
  supersessionReason?: string | null
  revocationOrderNumber?: string | null
  revokedAtUtc?: string | null
  revocationReason?: string | null
  projectAssignments: BACProjectAssignmentDto[]
  createdAt: string
}

export interface CreateBACAppointmentRequest {
  bacCommitteeId: string
  officialName: string
  officialPosition?: string | null
  officeOrUnitName?: string | null
  appointmentRole: BACAppointmentRole
  customRoleLabel?: string | null
  scope: BACAppointmentScope
  appointmentOrderNumber: string
  appointmentDate: string
  appointingAuthority: string
  effectiveFrom: string
  effectiveTo?: string | null
  supportingDocumentFileId?: string | null
  userId?: string | null
}

export interface SupersedeBACAppointmentRequest {
  officialName: string
  officialPosition?: string | null
  officeOrUnitName?: string | null
  appointmentRole: BACAppointmentRole
  customRoleLabel?: string | null
  scope: BACAppointmentScope
  appointmentOrderNumber: string
  appointmentDate: string
  appointingAuthority: string
  effectiveFrom: string
  effectiveTo?: string | null
  reason: string
  supportingDocumentFileId?: string | null
  userId?: string | null
  activateImmediately: boolean
}

export interface RevokeBACAppointmentRequest {
  revocationOrderNumber?: string | null
  reason: string
}

export interface CreateBACProjectAssignmentRequest {
  procurementProjectId: string
  effectiveFrom: string
  effectiveTo?: string | null
  remarks?: string | null
}

export interface BacAppointmentVerificationResult {
  isVerified: boolean
  matchedAppointmentId?: string | null
  matchedCommitteeId?: string | null
  officialName?: string | null
  appointmentRole?: BACAppointmentRole | null
  reason?: string | null
}

export interface ErpUserOption {
  id: string
  fullName: string
  username: string
  email: string
  officeName?: string | null
  isActive: boolean
}

export interface ProcurementProjectOption {
  id: string
  title: string
  contractNo?: string | null
  status?: string | null
}

export interface ParsedBacApiError {
  status?: number
  kind: 'unauthorized' | 'forbidden' | 'not_found' | 'conflict' | 'validation' | 'server'
  message: string
}

export function extractBacApiError(err: unknown, fallback = 'Operation failed.'): ParsedBacApiError {
  const axiosErr = err as {
    response?: {
      status?: number
      data?: {
        message?: string
        title?: string
        errors?: Record<string, string[] | string> | string[]
      }
    }
    message?: string
  }

  const status = axiosErr?.response?.status
  const data = axiosErr?.response?.data
  let detail = data?.message || data?.title || ''

  if (!detail && data?.errors) {
    if (Array.isArray(data.errors)) {
      detail = data.errors.join(' ')
    } else if (typeof data.errors === 'object') {
      const first = Object.values(data.errors).flat()[0]
      if (first) detail = String(first)
    }
  }

  if (status === 401) {
    return {
      status,
      kind: 'unauthorized',
      message: detail || 'Your session has expired. Please sign in again.',
    }
  }
  if (status === 403) {
    return {
      status,
      kind: 'forbidden',
      message: detail || 'You are not authorized to perform this action in the active tenant.',
    }
  }
  if (status === 404) {
    return {
      status,
      kind: 'not_found',
      message: detail || 'The requested record was not found in the active tenant.',
    }
  }
  if (status === 409) {
    return {
      status,
      kind: 'conflict',
      message:
        detail ||
        'A conflict occurred (duplicate active record or concurrent modification). Please refresh and try again.',
    }
  }
  if (status === 400 || status === 422) {
    return {
      status,
      kind: 'validation',
      message: detail || 'Please check the entered values and try again.',
    }
  }

  return {
    status,
    kind: 'server',
    message: detail || axiosErr?.message || fallback,
  }
}

export type VerificationCategory =
  | 'valid'
  | 'missing_project_assignment'
  | 'expired'
  | 'revoked_or_superseded'
  | 'no_appointment'

export function classifyVerificationResult(
  result: BacAppointmentVerificationResult,
): VerificationCategory {
  if (result.isVerified) return 'valid'
  const reason = (result.reason || '').toLowerCase()
  if (reason.includes('project assignment')) return 'missing_project_assignment'
  if (reason.includes('effective-dated') || reason.includes('expired') || reason.includes('requested date')) {
    return 'expired'
  }
  if (reason.includes('revoked') || reason.includes('replaced') || reason.includes('superseded')) {
    return 'revoked_or_superseded'
  }
  return 'no_appointment'
}

export function isAppointmentClosed(status: BACAppointmentStatus): boolean {
  return status === 'Replaced' || status === 'Revoked' || status === 'Expired'
}
