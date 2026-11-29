export type TodaySession = {
  queueSessionId: string;
  status: string;
  pauseReason?: string | null;
  pausedAt?: string | null;
};

export type ConsultationPrescription = {
  prescriptionId: string;
  drug: string;
  dose: string;
  frequency: string;
  duration: string;
};

export type ConsultationVisit = {
  visitId: string;
  date: string;
  diagnosis: string;
  notes: string;
  prescriptions: ConsultationPrescription[];
};

export type ConsultationContext = {
  appointmentId: string;
  temporaryNumber: number;
  realNumber?: number | null;
  type: "Normal" | "Urgent" | string;
  status: string;
  patientLabel?: string | null;
  fullName?: string | null;
  /** ISO date (yyyy-MM-dd) or null; age is derived in the UI. */
  dateOfBirth?: string | null;
  allergies?: string | null;
  /** Doctor-only private reminder about this patient (FR-131); never sent to patients. */
  pinnedNote?: string | null;
  visit?: ConsultationVisit | null;
  history: ConsultationVisit[];
};

export type ConsultationPrescriptionInput = {
  drug: string;
  dose?: string;
  frequency?: string;
  duration?: string;
};

export type UpsertConsultationPayload = {
  diagnosis?: string;
  notes?: string;
  prescriptions: ConsultationPrescriptionInput[];
};

export type DoctorAppointment = {
  appointmentId: string;
  patientMembershipId?: string | null;
  bookedByUserId: string;
  type: "Normal" | "Urgent" | string;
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

export async function getTodaySession(): Promise<TodaySession | null> {
  const response = await fetch("/api/v1/queue-sessions/today", {
    credentials: "include",
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as TodaySession | null;
}

export async function listTodayAppointments(): Promise<DoctorAppointment[]> {
  const response = await fetch("/api/v1/appointments/today", {
    credentials: "include",
  });
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as DoctorAppointment[];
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

export async function getConsultation(
  appointmentId: string,
): Promise<ConsultationContext> {
  const response = await fetch(
    `/api/v1/appointments/${appointmentId}/consultation`,
    { credentials: "include" },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as ConsultationContext;
}

export async function upsertConsultation(
  appointmentId: string,
  payload: UpsertConsultationPayload,
): Promise<ConsultationVisit> {
  const response = await fetch(
    `/api/v1/appointments/${appointmentId}/consultation`,
    {
      method: "PUT",
      credentials: "include",
      headers: jsonHeaders(),
      body: JSON.stringify(payload),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  return (await response.json()) as ConsultationVisit;
}

export async function updatePinnedNote(
  appointmentId: string,
  pinnedNote: string,
): Promise<string | null> {
  const response = await fetch(
    `/api/v1/appointments/${appointmentId}/pinned-note`,
    {
      method: "PUT",
      credentials: "include",
      headers: jsonHeaders(),
      body: JSON.stringify({ pinnedNote }),
    },
  );
  if (!response.ok) {
    throw new Error(await parseError(response));
  }
  const body = (await response.json()) as { pinnedNote?: string | null };
  return body.pinnedNote ?? null;
}
