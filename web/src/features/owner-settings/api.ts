import { asString } from "../../lib/coerce";
export type ClinicSettings = {
  urgentRatio: number;
  headToClinicThreshold: number;
  autoAbsenceTimeoutMinutes: number;
  repeatedAbsenceThreshold: number;
  workingHoursJson: string | null;
  timezone: string;
  priorityMode: "NormalOnly" | "RequestWithApproval" | "ReceptionOnly";
};

export type ClinicBranding = {
  logoUrl: string | null;
  primaryColor: string | null;
  secondaryColor: string | null;
};

export type ClinicSettingsResponse = {
  clinicId: string;
  name: string;
  subdomainSlug: string;
  /** Null while the owner's setup wizard is unfinished. */
  onboardingCompletedAt: string | null;
  settings: ClinicSettings;
};

export type ClinicProfile = {
  name: string;
  specialty: string;
};

export type ClinicBrandingResponse = {
  clinicId: string;
  profile: ClinicProfile;
  branding: ClinicBranding;
};

export type ClinicQrResponse = {
  clinicId: string;
  subdomainSlug: string;
  qrCodeUrl: string | null;
};

function csrfToken(): string | undefined {
  if (typeof document === "undefined") {
    return undefined;
  }
  const match = document.cookie
    .split("; ")
    .find((row) => row.startsWith("cq_csrf="));
  return match ? decodeURIComponent(match.slice("cq_csrf=".length)) : undefined;
}

function jsonHeaders(): HeadersInit {
  const headers: Record<string, string> = {
    "Content-Type": "application/json",
  };
  const csrf = csrfToken();
  if (csrf) {
    headers["X-CSRF-Token"] = csrf;
  }
  return headers;
}

async function parseError(response: Response): Promise<string> {
  try {
    const body = (await response.json()) as { detail?: string; title?: string };
    return body.detail ?? body.title ?? response.statusText;
  } catch {
    return response.statusText;
  }
}

function mapSettings(raw: Record<string, unknown>): ClinicSettings {
  return {
    urgentRatio: Number(raw.urgentRatio ?? raw.UrgentRatio ?? 2),
    headToClinicThreshold: Number(
      raw.headToClinicThreshold ?? raw.HeadToClinicThreshold ?? 4,
    ),
    autoAbsenceTimeoutMinutes: Number(
      raw.autoAbsenceTimeoutMinutes ?? raw.AutoAbsenceTimeoutMinutes ?? 15,
    ),
    repeatedAbsenceThreshold: Number(
      raw.repeatedAbsenceThreshold ?? raw.RepeatedAbsenceThreshold ?? 2,
    ),
    workingHoursJson:
      (raw.workingHoursJson as string | null | undefined) ??
      (raw.WorkingHoursJson as string | null | undefined) ??
      null,
    timezone: asString(raw.timezone ?? raw.Timezone, "Africa/Cairo"),
    priorityMode: asString(
      raw.priorityMode ?? raw.PriorityMode,
      "RequestWithApproval",
    ) as ClinicSettings["priorityMode"],
  };
}

function mapBranding(raw: Record<string, unknown>): ClinicBranding {
  return {
    logoUrl:
      (raw.logoUrl as string | null | undefined) ??
      (raw.LogoUrl as string | null | undefined) ??
      null,
    primaryColor:
      (raw.primaryColor as string | null | undefined) ??
      (raw.PrimaryColor as string | null | undefined) ??
      null,
    secondaryColor:
      (raw.secondaryColor as string | null | undefined) ??
      (raw.SecondaryColor as string | null | undefined) ??
      null,
  };
}

export async function getClinicSettings(
  clinicId: string,
): Promise<ClinicSettingsResponse> {
  const response = await fetch(`/api/v1/clinics/${clinicId}/settings`, {
    credentials: "include",
  });
  if (!response.ok) throw new Error(await parseError(response));
  const body = (await response.json()) as Record<string, unknown>;
  const settingsRaw = (body.settings ?? body.Settings ?? {}) as Record<
    string,
    unknown
  >;
  return {
    clinicId: asString(body.clinicId ?? body.ClinicId, clinicId),
    name: asString(body.name ?? body.Name, ""),
    subdomainSlug: asString(body.subdomainSlug ?? body.SubdomainSlug, ""),
    onboardingCompletedAt:
      (body.onboardingCompletedAt as string | null | undefined) ?? null,
    settings: mapSettings(settingsRaw),
  };
}

export async function patchClinicSettings(
  clinicId: string,
  patch: Partial<{
    urgentRatio: number;
    headToClinicThreshold: number;
    autoAbsenceTimeoutMinutes: number;
    repeatedAbsenceThreshold: number;
    workingHoursJson: string | null;
    timezone: string;
    priorityMode: string;
  }>,
): Promise<ClinicSettings> {
  const response = await fetch(`/api/v1/clinics/${clinicId}/settings`, {
    method: "PATCH",
    credentials: "include",
    headers: jsonHeaders(),
    body: JSON.stringify(patch),
  });
  if (!response.ok) throw new Error(await parseError(response));
  const body = (await response.json()) as Record<string, unknown>;
  const settingsRaw = (body.settings ?? body.Settings ?? {}) as Record<
    string,
    unknown
  >;
  return mapSettings(settingsRaw);
}

export async function getClinicBranding(
  clinicId: string,
): Promise<ClinicBrandingResponse> {
  const response = await fetch(`/api/v1/clinics/${clinicId}/branding`, {
    credentials: "include",
  });
  if (!response.ok) throw new Error(await parseError(response));
  const body = (await response.json()) as Record<string, unknown>;
  const brandingRaw = (body.branding ?? body.Branding ?? {}) as Record<
    string,
    unknown
  >;
  const profileRaw = (body.profile ?? body.Profile ?? {}) as Record<
    string,
    unknown
  >;
  return {
    clinicId: asString(body.clinicId ?? body.ClinicId, clinicId),
    profile: {
      name: asString(profileRaw.name ?? profileRaw.Name, ""),
      specialty: asString(profileRaw.specialty ?? profileRaw.Specialty, ""),
    },
    branding: mapBranding(brandingRaw),
  };
}

export async function patchClinicBranding(
  clinicId: string,
  patch: Partial<{
    logoUrl: string | null;
    primaryColor: string | null;
    secondaryColor: string | null;
    name: string;
    specialty: string;
  }>,
): Promise<ClinicBranding> {
  const response = await fetch(`/api/v1/clinics/${clinicId}/branding`, {
    method: "PATCH",
    credentials: "include",
    headers: jsonHeaders(),
    body: JSON.stringify(patch),
  });
  if (!response.ok) throw new Error(await parseError(response));
  const body = (await response.json()) as Record<string, unknown>;
  const brandingRaw = (body.branding ?? body.Branding ?? {}) as Record<
    string,
    unknown
  >;
  return mapBranding(brandingRaw);
}

export async function getClinicQr(clinicId: string): Promise<ClinicQrResponse> {
  const response = await fetch(`/api/v1/clinics/${clinicId}/qr-code`, {
    credentials: "include",
  });
  if (!response.ok) throw new Error(await parseError(response));
  const body = (await response.json()) as Record<string, unknown>;
  return {
    clinicId: asString(body.clinicId ?? body.ClinicId, clinicId),
    subdomainSlug: asString(body.subdomainSlug ?? body.SubdomainSlug, ""),
    qrCodeUrl:
      (body.qrCodeUrl as string | null | undefined) ??
      (body.QrCodeUrl as string | null | undefined) ??
      null,
  };
}

/** Marks the owner's setup wizard as finished (idempotent). */
export async function completeClinicOnboarding(
  clinicId: string,
): Promise<{ onboardingCompletedAt: string | null }> {
  const response = await fetch(
    `/api/v1/clinics/${clinicId}/onboarding/complete`,
    { method: "POST", credentials: "include", headers: jsonHeaders() },
  );
  if (!response.ok) throw new Error(await parseError(response));
  const body = (await response.json()) as Record<string, unknown>;
  return {
    onboardingCompletedAt:
      (body.onboardingCompletedAt as string | null | undefined) ?? null,
  };
}
