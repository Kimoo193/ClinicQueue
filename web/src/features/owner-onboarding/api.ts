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

export async function inviteStaff(
  clinicId: string,
  kind: StaffKind,
  payload: { email: string; name: string },
): Promise<void> {
  const response = await apiFetch(
    `/api/v1/clinics/${clinicId}/memberships/${kind}`,
    { method: "POST", body: JSON.stringify(payload) },
  );
  if (!response.ok) throw new Error(await parseError(response));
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
