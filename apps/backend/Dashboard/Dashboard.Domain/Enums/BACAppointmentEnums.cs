namespace ERPEZ.Domain.Enums;

/// <summary>
/// Extensible committee classification supporting BAC, TWG, Secretariat, and custom agency bodies.
/// </summary>
public enum BACCommitteeType
{
    BAC = 0,
    TWG = 1,
    Secretariat = 2,
    Other = 3
}

/// <summary>
/// Official BAC/TWG/Secretariat appointment role. Supports extensible authorized roles via OtherAuthorizedRole + CustomRoleLabel.
/// </summary>
public enum BACAppointmentRole
{
    Chairperson = 0,
    ViceChairperson = 1,
    RegularMember = 2,
    ProvisionalMember = 3,
    AlternateMember = 4,
    SecretariatHead = 5,
    SecretariatMember = 6,
    TWGChairperson = 7,
    TWGMember = 8,
    OtherAuthorizedRole = 9
}

/// <summary>
/// Distinguishes agency-level standing committee appointments from project-specific appointments.
/// </summary>
public enum BACAppointmentScope
{
    CommitteeStanding = 0,
    ProjectSpecific = 1
}

/// <summary>
/// Effective-dated lifecycle state of an official BAC/TWG appointment.
/// Separate from ERP user roles, permissions, and BiddingRound status.
/// </summary>
public enum BACAppointmentStatus
{
    Draft = 0,
    Active = 1,
    Expired = 2,
    Replaced = 3,
    Revoked = 4
}
