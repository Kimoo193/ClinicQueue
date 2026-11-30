import { apiFetch, parseError } from "@/lib/api";

export type StaffKind = "receptionists" | "doctors";

export type StaffMember = {
  membershipId: string;
  userId: string;
  emailOrPhone: string;
  status: string;
  createdAt: string;
  /** True until the invited person has set a password with their one-time setup code. */
  setupPending: boolean;
};

/** One-time setup code. Shown to the owner once; the server only stores its hash. */
export type StaffSetupCode = {
  setupToken: string;
  /** Relative path such as `/setup?token=...`. */
  setupLink: string;
  setupExpiresAt: string;
};

export type StaffInvite = {
  membershipId: string;
  userId: string;
  name: string;
  /** False when the person already has a password: they just log in, no code is issued. */
  setupRequired: boolean;
  setupToken: string | null;
  setupLink: string | null;
  setupExpiresAt: string | null;
  /** True when the identity is already pending setup with another clinic: no code is issued here. */
  setupPendingElsewhere: boolean;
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

export async function inviteStaff(
  clinicId: string,
  kind: StaffKind,
  payload: { email: string; name: string },
): Promise<StaffInvite> {
  const response = await apiFetch(
    `/api/v1/clinics/${clinicId}/memberships/${kind}`,
    { method: "POST", body: JSON.stringify(payload) },
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as StaffInvite;
}

export async function regenerateSetupCode(
  clinicId: string,
  kind: StaffKind,
  membershipId: string,
): Promise<StaffSetupCode> {
  const response = await apiFetch(
    `/api/v1/clinics/${clinicId}/memberships/${kind}/${membershipId}/setup-code`,
    { method: "POST" },
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as StaffSetupCode;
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
