import { apiFetch, parseError } from "@/lib/api";

export type StaffKind = "receptionists" | "doctors";

export type StaffMember = {
  membershipId: string;
  userId: string;
  emailOrPhone: string;
  status: string;
  createdAt: string;
};

export async function listStaff(
  clinicId: string,
  kind: StaffKind,
): Promise<StaffMember[]> {
  const response = await apiFetch(
    `/api/v1/clinics/${clinicId}/memberships/${kind}`,
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as StaffMember[];
}

export async function revokeStaff(
  clinicId: string,
  kind: StaffKind,
  membershipId: string,
): Promise<void> {
  const response = await apiFetch(
    `/api/v1/clinics/${clinicId}/memberships/${kind}/${membershipId}`,
    { method: "DELETE" },
  );
  if (!response.ok) throw new Error(await parseError(response));
}

/** Raw code + link, returned once when an invitation is created or re-issued. */
export type StaffInvitationIssued = {
  invitationId: string;
  role: string;
  displayName: string | null;
  code: string;
  /** Relative path such as `/join-staff?code=...`. */
  link: string;
  expiresAt: string;
};

export type PendingStaffInvitation = {
  invitationId: string;
  role: string;
  displayName: string | null;
  createdAt: string;
  expiresAt: string;
  expired: boolean;
};

export async function createStaffInvitation(
  clinicId: string,
  kind: StaffKind,
  name?: string,
): Promise<StaffInvitationIssued> {
  const response = await apiFetch(
    `/api/v1/clinics/${clinicId}/memberships/${kind}`,
    { method: "POST", body: JSON.stringify({ name: name ?? null }) },
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as StaffInvitationIssued;
}

export async function listStaffInvitations(
  clinicId: string,
): Promise<PendingStaffInvitation[]> {
  const response = await apiFetch(`/api/v1/clinics/${clinicId}/staff-invitations`);
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as PendingStaffInvitation[];
}

export async function revokeStaffInvitation(
  clinicId: string,
  invitationId: string,
): Promise<void> {
  const response = await apiFetch(
    `/api/v1/clinics/${clinicId}/staff-invitations/${invitationId}`,
    { method: "DELETE" },
  );
  if (!response.ok) throw new Error(await parseError(response));
}

export async function reissueStaffInvitation(
  clinicId: string,
  invitationId: string,
): Promise<StaffInvitationIssued> {
  const response = await apiFetch(
    `/api/v1/clinics/${clinicId}/staff-invitations/${invitationId}/reissue`,
    { method: "POST" },
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as StaffInvitationIssued;
}
