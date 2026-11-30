import { apiFetch, parseError } from "@/lib/api";
import { TERMS_VERSION } from "@/features/legal/legalVersion";

import type {
  AuthUserResponse,
  PublicClinicProfile,
} from "./types";

export async function loginRequest(
  emailOrPhone: string,
  password: string,
  clinicId?: string,
): Promise<AuthUserResponse> {
  const response = await apiFetch("/api/v1/auth/login", {
    method: "POST",
    skipUnauthorizedHandler: true,
    body: JSON.stringify({
      emailOrPhone,
      password,
      clinicId: clinicId ?? null,
    }),
  });

  if (!response.ok) {
    throw new Error(await parseError(response));
  }

  return (await response.json()) as AuthUserResponse;
}

/** Register failure carrying the API's machine-readable ProblemDetails `code` (e.g. "offline_record_exists"). */
export class RegisterError extends Error {
  readonly code: string | undefined;

  constructor(message: string, code: string | undefined) {
    super(message);
    this.name = "RegisterError";
    this.code = code;
  }
}

export async function registerRequest(
  emailOrPhone: string,
  password: string,
  clinicId: string | undefined,
  acceptTerms: boolean,
): Promise<void> {
  const response = await apiFetch("/api/v1/auth/register", {
    method: "POST",
    skipUnauthorizedHandler: true,
    body: JSON.stringify({
      emailOrPhone,
      password,
      clinicId: clinicId ?? null,
      acceptTerms,
      termsVersion: TERMS_VERSION,
    }),
  });

  if (!response.ok) {
    const code = await readProblemCode(response.clone());
    throw new RegisterError(await parseError(response), code);
  }
}

async function readProblemCode(response: Response): Promise<string | undefined> {
  try {
    const body = (await response.json()) as { code?: unknown };
    return typeof body.code === "string" ? body.code : undefined;
  } catch {
    return undefined;
  }
}

export type StaffInvitationPreview = { clinicName: string; role: string };

export type StaffInvitationFailure = "invalid" | "identifier_exists" | "already_member" | "other";

export class StaffInvitationError extends Error {
  readonly failure: StaffInvitationFailure;

  constructor(failure: StaffInvitationFailure) {
    super(failure);
    this.name = "StaffInvitationError";
    this.failure = failure;
  }
}

/** Clinic name and role for a valid code; null for any invalid, expired, revoked or redeemed code. */
export async function previewStaffInvitation(code: string): Promise<StaffInvitationPreview | null> {
  const response = await apiFetch(
    `/api/v1/staff-invitations/preview?code=${encodeURIComponent(code)}`,
    { skipUnauthorizedHandler: true },
  );
  if (response.status === 404) return null;
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as StaffInvitationPreview;
}

function staffInvitationFailure(status: number, conflict: StaffInvitationFailure): StaffInvitationError {
  if (status === 400) return new StaffInvitationError("invalid");
  if (status === 409) return new StaffInvitationError(conflict);
  return new StaffInvitationError("other");
}

/** Create a new staff account with an invitation code (anonymous). */
export async function redeemNewStaffInvitation(
  code: string,
  emailOrPhone: string,
  password: string,
  acceptTerms: boolean,
): Promise<{ userId: string; clinicId: string; role: string }> {
  const response = await apiFetch("/api/v1/auth/staff-invitations/redeem-new", {
    method: "POST",
    skipUnauthorizedHandler: true,
    body: JSON.stringify({ code, emailOrPhone, password, acceptTerms, termsVersion: TERMS_VERSION }),
  });
  if (!response.ok) throw staffInvitationFailure(response.status, "identifier_exists");
  return (await response.json()) as { userId: string; clinicId: string; role: string };
}

/** Attach the invitation's staff membership to the signed-in user. */
export async function redeemStaffInvitation(
  code: string,
): Promise<{ clinicId: string; role: string }> {
  const response = await apiFetch("/api/v1/staff-invitations/redeem", {
    method: "POST",
    body: JSON.stringify({ code }),
  });
  if (!response.ok) throw staffInvitationFailure(response.status, "already_member");
  return (await response.json()) as { clinicId: string; role: string };
}

export async function acceptTermsRequest(): Promise<void> {
  const response = await apiFetch("/api/v1/auth/accept-terms", {
    method: "POST",
    body: JSON.stringify({ acceptTerms: true, termsVersion: TERMS_VERSION }),
  });

  if (!response.ok) {
    throw new Error(await parseError(response));
  }
}

export async function createClinicRequest(input: {
  name: string;
  specialty: string;
  contact: string | null;
  adminEmail: string;
  adminPassword: string;
  acceptTerms: boolean;
}): Promise<{ clinicId: string; subdomainSlug: string }> {
  const response = await apiFetch("/api/v1/clinics", {
    method: "POST",
    skipUnauthorizedHandler: true,
    body: JSON.stringify({ ...input, termsVersion: TERMS_VERSION }),
  });

  if (!response.ok) {
    throw new Error(await parseError(response));
  }

  return (await response.json()) as { clinicId: string; subdomainSlug: string };
}

export async function switchClinicRequest(
  clinicId: string,
): Promise<AuthUserResponse> {
  const response = await apiFetch("/api/v1/auth/switch-clinic", {
    method: "POST",
    body: JSON.stringify({ clinicId }),
  });

  if (!response.ok) {
    throw new Error(await parseError(response));
  }

  return (await response.json()) as AuthUserResponse;
}

export async function logoutRequest(): Promise<void> {
  const response = await apiFetch("/api/v1/auth/logout", {
    method: "POST",
    skipUnauthorizedHandler: true,
  });

  if (!response.ok && response.status !== 204) {
    throw new Error(await parseError(response));
  }
}

export async function refreshRequest(): Promise<boolean> {
  const response = await apiFetch("/api/v1/auth/refresh", {
    method: "POST",
    skipUnauthorizedHandler: true,
  });
  return response.ok;
}

export async function meRequest(): Promise<AuthUserResponse | null> {
  const response = await apiFetch("/api/v1/auth/me", {
    skipUnauthorizedHandler: true,
  });
  if (response.status === 401) {
    return null;
  }
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as AuthUserResponse;
}

export async function getClinicBySlug(
  slug: string,
): Promise<PublicClinicProfile | null> {
  const response = await apiFetch(
    `/api/v1/clinics/by-slug/${encodeURIComponent(slug)}`,
    { skipUnauthorizedHandler: true },
  );
  if (response.status === 404) {
    return null;
  }
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as PublicClinicProfile;
}

/** Authenticated user joins an active clinic as Patient (post bare-register / QR). */
export async function joinClinicAsPatient(
  clinicId: string,
): Promise<{ clinicId: string; clinicName: string; membershipId: string }> {
  const response = await apiFetch(`/api/v1/clinics/${clinicId}/join`, {
    method: "POST",
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as {
    clinicId: string;
    clinicName: string;
    membershipId: string;
  };
}
