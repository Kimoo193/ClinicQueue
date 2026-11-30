import { asString } from "../../lib/coerce";
import {
  parseClinicWorkingHours,
  type ClinicWorkingHours,
} from "../../lib/workingHours";

export type PriorityMode =
  | "NormalOnly"
  | "RequestWithApproval"
  | "ReceptionOnly";

export type ReceptionAppointment = {
  appointmentId: string;
  patientMembershipId?: string | null;
  bookedByUserId: string;
  type: string;
  method: string;
  status: string;
  temporaryNumber: number;
  realNumber?: number | null;
  isInstantEntry: boolean;
  possibleUrgentFlag: boolean;
  repeatedAbsenceFlag?: boolean;
  absenceCount?: number;
  membershipStatus?: string | null;
  depositConfirmed?: boolean;
  patientLabel?: string | null;
  hasAppAccess?: boolean;
  urgencyRequested?: boolean;
  urgencyStatus?: string;
  urgencyRejectReason?: string | null;
};

export type TodaySession = {
  queueSessionId: string;
  status: string;
  pauseReason?: string | null;
  pausedAt?: string | null;
};

export type ConfirmArrivalResponse = {
  appointmentId: string;
  realNumber?: number | null;
  status: string;
  waitingForUrgentRatio?: boolean;
};

export type OnBehalfPayload = {
  clinicId: string;
  patientRef: string;
  day: string;
  type: "Normal" | "Urgent";
  method: "WalkIn" | "PhoneDeposit";
};

export type InstantEntryPayload = {
  clinicId: string;
  patientRef: string;
  reason: string;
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

export async function listTodayAppointments(): Promise<ReceptionAppointment[]> {
  const response = await fetch("/api/v1/appointments/today", {
    credentials: "include",
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as ReceptionAppointment[];
}

export async function confirmArrival(
  appointmentId: string,
): Promise<ConfirmArrivalResponse> {
  const response = await fetch(
    `/api/v1/appointments/${appointmentId}/confirm-arrival`,
    {
      method: "POST",
      credentials: "include",
      headers: jsonHeaders(),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as ConfirmArrivalResponse;
}

export async function callNext(appointmentId: string): Promise<void> {
  const response = await fetch(
    `/api/v1/appointments/${appointmentId}/call-next`,
    {
      method: "POST",
      credentials: "include",
      headers: jsonHeaders(),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
}

export async function setAppointmentType(
  appointmentId: string,
  type: "Normal" | "Urgent",
): Promise<void> {
  const response = await fetch(`/api/v1/appointments/${appointmentId}/type`, {
    method: "PATCH",
    credentials: "include",
    headers: jsonHeaders(),
    body: JSON.stringify({ type }),
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
}

export async function approveUrgency(appointmentId: string): Promise<void> {
  const response = await fetch(
    `/api/v1/appointments/${appointmentId}/urgency/approve`,
    {
      method: "POST",
      credentials: "include",
      headers: jsonHeaders(),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
}

export async function rejectUrgency(
  appointmentId: string,
  reason?: string,
): Promise<void> {
  const response = await fetch(
    `/api/v1/appointments/${appointmentId}/urgency/reject`,
    {
      method: "POST",
      credentials: "include",
      headers: jsonHeaders(),
      body: JSON.stringify({ reason: reason ?? null }),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
}

export type BookingPolicy = {
  priorityMode: PriorityMode;
  timezone: string;
  workingHours: ClinicWorkingHours | null;
};

export async function getBookingPolicy(
  clinicId: string,
): Promise<BookingPolicy> {
  const response = await fetch(`/api/v1/clinics/${clinicId}/booking-policy`, {
    credentials: "include",
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  const body = (await response.json()) as Record<string, unknown>;
  return {
    priorityMode: asString(
      body.priorityMode ?? body.PriorityMode,
      "RequestWithApproval",
    ) as PriorityMode,
    timezone: asString(body.timezone, "Africa/Cairo"),
    workingHours: parseClinicWorkingHours(body.workingHours),
  };
}

export async function bookOnBehalf(
  payload: OnBehalfPayload,
): Promise<{ appointmentId: string; temporaryNumber: number }> {
  const response = await fetch("/api/v1/appointments/on-behalf", {
    method: "POST",
    credentials: "include",
    headers: jsonHeaders(),
    body: JSON.stringify(payload),
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as {
    appointmentId: string;
    temporaryNumber: number;
  };
}

export async function instantEntry(
  payload: InstantEntryPayload,
): Promise<{ appointmentId: string; realNumber: number; status: string }> {
  const response = await fetch("/api/v1/appointments/instant-entry", {
    method: "POST",
    credentials: "include",
    headers: jsonHeaders(),
    body: JSON.stringify(payload),
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as {
    appointmentId: string;
    realNumber: number;
    status: string;
  };
}

export async function restrictBooking(
  membershipId: string,
): Promise<{ membershipId: string; status: string }> {
  const response = await fetch(
    `/api/v1/patients/${membershipId}/restrict-booking`,
    {
      method: "POST",
      credentials: "include",
      headers: jsonHeaders(),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as { membershipId: string; status: string };
}

export async function getTodaySession(): Promise<TodaySession | null> {
  const response = await fetch("/api/v1/queue-sessions/today", {
    credentials: "include",
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as TodaySession | null;
}

export async function pauseSession(
  sessionId: string,
  reason: string,
): Promise<{ queueSessionId: string; status: string; pausedAt: string }> {
  const response = await fetch(`/api/v1/queue-sessions/${sessionId}/pause`, {
    method: "POST",
    credentials: "include",
    headers: jsonHeaders(),
    body: JSON.stringify({ reason }),
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as {
    queueSessionId: string;
    status: string;
    pausedAt: string;
  };
}

export async function resumeSession(
  sessionId: string,
): Promise<{ queueSessionId: string; status: string }> {
  const response = await fetch(`/api/v1/queue-sessions/${sessionId}/resume`, {
    method: "POST",
    credentials: "include",
    headers: jsonHeaders(),
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as { queueSessionId: string; status: string };
}

/** Manual absence for a called (Inside) patient — advances the queue. */
export async function markAbsent(appointmentId: string): Promise<void> {
  const response = await fetch(
    `/api/v1/appointments/${appointmentId}/mark-absent`,
    {
      method: "POST",
      credentials: "include",
      headers: jsonHeaders(),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
}

export type OfflinePatient = {
  membershipId: string;
  userId: string;
  name?: string | null;
  phone: string;
  hasAppAccess: boolean;
};

export type PatientSearchHit = OfflinePatient & { status: string };

export async function createOfflinePatient(payload: {
  name: string;
  phone: string;
}): Promise<OfflinePatient> {
  const response = await fetch("/api/v1/patients", {
    method: "POST",
    credentials: "include",
    headers: jsonHeaders(),
    body: JSON.stringify(payload),
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as OfflinePatient;
}

export async function searchPatients(q: string): Promise<PatientSearchHit[]> {
  const response = await fetch(
    `/api/v1/patients/search?q=${encodeURIComponent(q)}`,
    { credentials: "include" },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as PatientSearchHit[];
}

export async function activatePatientAccess(
  membershipId: string,
): Promise<{ userId: string; claimToken: string; expiresAt: string }> {
  const response = await fetch(
    `/api/v1/patients/${membershipId}/activate-access`,
    {
      method: "POST",
      credentials: "include",
      headers: jsonHeaders(),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as {
    userId: string;
    claimToken: string;
    expiresAt: string;
  };
}
