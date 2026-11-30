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

/** Complete an invited staff account with the owner's one-time setup code. */
export async function staffSetupRequest(
  token: string,
  password: string,
  acceptTerms: boolean,
): Promise<void> {
  const response = await apiFetch("/api/v1/auth/staff-setup", {
    method: "POST",
    skipUnauthorizedHandler: true,
    body: JSON.stringify({ token, password, acceptTerms, termsVersion: TERMS_VERSION }),
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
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
