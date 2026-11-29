import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
} from "react";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import { useActiveClinic } from "@/features/auth/AuthProvider";

import {
  callNext,
  getConsultation,
  getTodaySession,
  listTodayAppointments,
  pauseSession,
  resumeSession,
  upsertConsultation,
  type ConsultationContext,
  type ConsultationVisit,
  type DoctorAppointment,
} from "./api";
import { PinnedNoteCard } from "./PinnedNoteCard";

type Props = {
  /** When true, clinical fields are view-only (ClinicOwner oversight). */
  readOnlyClinical?: boolean;
};

type RxLine = { id: string; text: string };
type Draft = { notes: string; lines: RxLine[] };

const ACTIVE_STATUSES = ["Booked", "Present", "Inside"] as const;

function lineId(): string {
  return Math.random().toString(36).slice(2);
}

/** Collapse a stored prescription (drug + optional structured detail) into one editable line. */
function prescriptionToText(p: {
  drug: string;
  dose: string;
  frequency: string;
  duration: string;
}): string {
  return [p.drug, p.dose, p.frequency, p.duration]
    .map((part) => part.trim())
    .filter(Boolean)
    .join(" · ");
}

function draftFromVisit(visit: ConsultationVisit | null | undefined): Draft {
  return {
    notes: visit?.notes ?? "",
    lines:
      visit?.prescriptions.map((p) => ({
        id: lineId(),
        text: prescriptionToText(p),
      })) ?? [],
  };
}

function ageFromDob(dob: string | null | undefined): number | null {
  if (!dob) return null;
  const birth = new Date(dob);
  if (Number.isNaN(birth.getTime())) return null;
  const now = new Date();
  let age = now.getFullYear() - birth.getFullYear();
  const m = now.getMonth() - birth.getMonth();
  if (m < 0 || (m === 0 && now.getDate() < birth.getDate())) age -= 1;
  return age >= 0 && age < 130 ? age : null;
}

function draftStorageKey(appointmentId: string): string {
  return `cqc:consult:${appointmentId}`;
}

export function DoctorConsolePage({ readOnlyClinical = false }: Props = {}) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const { id: clinicId } = useActiveClinic();

  const [activeId, setActiveId] = useState<string | null>(null);
  const [draft, setDraft] = useState<Draft>({ notes: "", lines: [] });
  const [dirty, setDirty] = useState(false);
  const [historyOpen, setHistoryOpen] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [pauseOpen, setPauseOpen] = useState(false);
  const draftAppointmentRef = useRef<string | null>(null);

  const sessionQuery = useQuery({
    queryKey: ["doctor-session", clinicId],
    queryFn: getTodaySession,
    refetchInterval: 5_000,
  });

  const queueQuery = useQuery({
    queryKey: ["doctor-today", clinicId],
    queryFn: listTodayAppointments,
    refetchInterval: 5_000,
  });

  const appointments = useMemo(() => queueQuery.data ?? [], [queueQuery.data]);
  const waitingList = useMemo(
    () =>
      appointments.filter((a) =>
        (ACTIVE_STATUSES as readonly string[]).includes(a.status),
      ),
    [appointments],
  );
  const waitingCount = waitingList.length;

  // The patient in front of the doctor: an explicit selection, else whoever is Inside,
  // else the next arrived/booked patient at the front of the line.
  const resolvedActiveId = useMemo(() => {
    if (activeId && appointments.some((a) => a.appointmentId === activeId)) {
      return activeId;
    }
    const inside = waitingList.find((a) => a.status === "Inside");
    if (inside) return inside.appointmentId;
    const present = waitingList.find((a) => a.status === "Present");
    if (present) return present.appointmentId;
    return waitingList[0]?.appointmentId ?? null;
  }, [activeId, appointments, waitingList]);

  const consultationQuery = useQuery({
    queryKey: ["consultation", resolvedActiveId],
    queryFn: () => getConsultation(resolvedActiveId as string),
    enabled: Boolean(resolvedActiveId),
  });

  // Seed the editable draft when the active patient's record loads. A locally-saved draft for
  // this appointment wins (never lose work); otherwise take what the server has on file.
  useEffect(() => {
    const context = consultationQuery.data;
    if (!context || context.appointmentId === draftAppointmentRef.current) {
      return;
    }
    draftAppointmentRef.current = context.appointmentId;
    setHistoryOpen(false);
    setDirty(false);

    let restored: Draft | null = null;
    try {
      const raw = localStorage.getItem(draftStorageKey(context.appointmentId));
      if (raw) restored = JSON.parse(raw) as Draft;
    } catch {
      restored = null;
    }
    setDraft(restored ?? draftFromVisit(context.visit));
  }, [consultationQuery.data]);

  const persistDraft = (next: Draft) => {
    setDraft(next);
    setDirty(true);
    if (resolvedActiveId) {
      try {
        localStorage.setItem(
          draftStorageKey(resolvedActiveId),
          JSON.stringify(next),
        );
      } catch {
        /* storage full or unavailable — the in-memory draft still holds */
      }
    }
  };

  const invalidateQueue = async () => {
    await queryClient.invalidateQueries({ queryKey: ["doctor-session"] });
    await queryClient.invalidateQueries({ queryKey: ["doctor-today"] });
  };

  const saveMutation = useMutation({
    mutationFn: (appointmentId: string) =>
      upsertConsultation(appointmentId, {
        notes: draft.notes,
        prescriptions: draft.lines
          .filter((l) => l.text.trim())
          .map((l) => ({ drug: l.text.trim() })),
      }),
    onSuccess: async (_visit, appointmentId) => {
      setActionError(null);
      setDirty(false);
      try {
        localStorage.removeItem(draftStorageKey(appointmentId));
      } catch {
        /* ignore */
      }
      await queryClient.invalidateQueries({
        queryKey: ["consultation", appointmentId],
      });
    },
    onError: (error: Error) => setActionError(error.message),
  });

  const pauseMutation = useMutation({
    mutationFn: ({ sessionId, reason }: { sessionId: string; reason: string }) =>
      pauseSession(sessionId, reason),
    onSuccess: async () => {
      setActionError(null);
      setPauseOpen(false);
      await invalidateQueue();
    },
    onError: (error: Error) => setActionError(error.message),
  });

  const resumeMutation = useMutation({
    mutationFn: resumeSession,
    onSuccess: async () => {
      setActionError(null);
      await invalidateQueue();
    },
    onError: (error: Error) => setActionError(error.message),
  });

  const session = sessionQuery.data;
  const isPaused = session?.status === "Paused";
  const context = consultationQuery.data ?? null;

  const nextAppointment = useMemo(() => {
    if (!resolvedActiveId) return waitingList[0] ?? null;
    const idx = waitingList.findIndex(
      (a) => a.appointmentId === resolvedActiveId,
    );
    for (let i = idx + 1; i < waitingList.length; i += 1) {
      return waitingList[i] ?? null;
    }
    // Wrap to the first still-waiting patient that is not the current one.
    return waitingList.find((a) => a.appointmentId !== resolvedActiveId) ?? null;
  }, [waitingList, resolvedActiveId]);

  const goToPatient = async (appointment: DoctorAppointment | null) => {
    if (!appointment) return;
    // Bring a checked-in patient into the room as the doctor moves to them. The ClinicOwner's
    // read-only oversight view (readOnlyClinical) must never trigger this real queue mutation —
    // it may only change which patient's record is being *viewed*.
    if (
      !readOnlyClinical &&
      appointment.status === "Present" &&
      appointment.realNumber != null
    ) {
      try {
        await callNext(appointment.appointmentId);
        await invalidateQueue();
      } catch (error) {
        setActionError(error instanceof Error ? error.message : String(error));
      }
    }
    setActiveId(appointment.appointmentId);
  };

  const onSave = () => {
    if (readOnlyClinical || !resolvedActiveId) return;
    saveMutation.mutate(resolvedActiveId);
  };

  const onNext = async () => {
    if (!readOnlyClinical && resolvedActiveId && dirty) {
      await saveMutation.mutateAsync(resolvedActiveId).catch(() => undefined);
    }
    await goToPatient(nextAppointment);
  };

  return (
    <section className="cq-page" data-paused={isPaused ? "true" : "false"}>
      <ConsultationHeader
        waitingCount={
          sessionQuery.isLoading || queueQuery.isLoading || queueQuery.isError
            ? null
            : waitingCount
        }
        isPaused={isPaused}
        canControl={!readOnlyClinical && Boolean(session)}
        pausing={pauseMutation.isPending}
        resuming={resumeMutation.isPending}
        onPause={() => setPauseOpen(true)}
        onResume={() =>
          session && resumeMutation.mutate(session.queueSessionId)
        }
      />

      {readOnlyClinical ? (
        <p className="cq-banner-warning" role="status">
          {t("doctor.readOnlyBanner")}
        </p>
      ) : null}

      {isPaused ? (
        <div className="cq-paused-banner" role="status" aria-live="assertive">
          <div className="space-y-1">
            <p className="text-base font-semibold">
              {t("doctor.pausedBannerTitle")}
            </p>
            <p className="text-sm">
              {t("doctor.pausedBannerBody")}
              {session?.pauseReason ? ` — ${session.pauseReason}` : ""}
            </p>
          </div>
        </div>
      ) : null}

      {actionError ? (
        <p className="cq-alert" role="alert">
          {actionError}
        </p>
      ) : null}

      {queueQuery.isError ? (
        <p className="cq-alert" role="alert">
          {t("doctor.loadError")}
        </p>
      ) : null}

      {!resolvedActiveId ? (
        <div className="cq-section text-center">
          <p className="text-lg font-bold text-foreground">
            {t("doctor.consultation.emptyRoom")}
          </p>
          <p className="mt-1 text-sm text-muted-foreground">
            {queueQuery.isLoading
              ? t("doctor.loading")
              : t("doctor.consultation.emptyRoomHint")}
          </p>
        </div>
      ) : (
        <ConsultationPanel
          context={context}
          loading={consultationQuery.isLoading}
          draft={draft}
          dirty={dirty}
          readOnly={readOnlyClinical}
          saving={saveMutation.isPending}
          nextAppointment={nextAppointment}
          historyOpen={historyOpen}
          onToggleHistory={() => setHistoryOpen((v) => !v)}
          onNotesChange={(notes) => persistDraft({ ...draft, notes })}
          onLinesChange={(lines) => persistDraft({ ...draft, lines })}
          onSave={onSave}
          onNext={() => void onNext()}
        />
      )}

      <WaitingList
        rows={waitingList}
        activeId={resolvedActiveId}
        onSelect={(appointment) => setActiveId(appointment.appointmentId)}
      />

      {pauseOpen && session ? (
        <PauseDialog
          busy={pauseMutation.isPending}
          onCancel={() => setPauseOpen(false)}
          onConfirm={(reason) =>
            pauseMutation.mutate({
              sessionId: session.queueSessionId,
              reason,
            })
          }
        />
      ) : null}
    </section>
  );
}

function ConsultationHeader({
  waitingCount,
  isPaused,
  canControl,
  pausing,
  resuming,
  onPause,
  onResume,
}: {
  waitingCount: number | null;
  isPaused: boolean;
  canControl: boolean;
  pausing: boolean;
  resuming: boolean;
  onPause: () => void;
  onResume: () => void;
}) {
  const { t } = useTranslation();
  return (
    <header className="flex items-center justify-between gap-4 rounded-2xl border border-border bg-card px-5 py-4 shadow-sm">
      <div className="flex items-baseline gap-2">
        <span className="text-base font-bold text-muted-foreground">
          {t("doctor.consultation.waiting")}
        </span>
        <span className="text-3xl font-extrabold tabular-nums text-foreground">
          {waitingCount === null ? "…" : waitingCount}
        </span>
      </div>
      {canControl ? (
        isPaused ? (
          <Button
            type="button"
            className="cq-touch-btn shrink-0"
            disabled={resuming}
            onClick={onResume}
          >
            {resuming ? t("doctor.resuming") : t("doctor.resume")}
          </Button>
        ) : (
          <button
            type="button"
            onClick={onPause}
            disabled={pausing}
            className="inline-flex h-11 shrink-0 items-center gap-2 rounded-xl border-[1.5px] border-[#e8b3b3] bg-[#fdf0f0] px-5 text-[15px] font-bold text-[#c0424b] disabled:opacity-60"
          >
            <span aria-hidden>⏸</span>
            {t("doctor.pause")}
          </button>
        )
      ) : null}
    </header>
  );
}

function ConsultationPanel({
  context,
  loading,
  draft,
  dirty,
  readOnly,
  saving,
  nextAppointment,
  historyOpen,
  onToggleHistory,
  onNotesChange,
  onLinesChange,
  onSave,
  onNext,
}: {
  context: ConsultationContext | null;
  loading: boolean;
  draft: Draft;
  dirty: boolean;
  readOnly: boolean;
  saving: boolean;
  nextAppointment: DoctorAppointment | null;
  historyOpen: boolean;
  onToggleHistory: () => void;
  onNotesChange: (notes: string) => void;
  onLinesChange: (lines: RxLine[]) => void;
  onSave: () => void;
  onNext: () => void;
}) {
  const { t } = useTranslation();

  if (loading && !context) {
    return (
      <div className="cq-section">
        <p className="text-sm text-muted-foreground">{t("doctor.loading")}</p>
      </div>
    );
  }
  if (!context) return null;

  return (
    <div className="relative grid gap-4 lg:grid-cols-[minmax(0,420px)_minmax(0,1fr)]">
      <div className="flex flex-col gap-4">
        <PatientContext
          context={context}
          historyOpen={historyOpen}
          onToggleHistory={onToggleHistory}
        />
        <PinnedNoteCard
          key={context.appointmentId}
          appointmentId={context.appointmentId}
          pinnedNote={context.pinnedNote ?? null}
          readOnly={readOnly}
        />
      </div>

      <div className="flex flex-col gap-4 rounded-2xl border border-border bg-card p-5">
        <RecordEditor
          draft={draft}
          dirty={dirty}
          readOnly={readOnly}
          onNotesChange={onNotesChange}
          onLinesChange={onLinesChange}
        />

        <div className="mt-auto flex items-stretch gap-3 pt-3">
          <button
            type="button"
            onClick={onSave}
            disabled={readOnly || saving || !dirty}
            className="rounded-2xl border-[1.5px] border-border bg-card px-7 text-[17px] font-bold text-foreground disabled:opacity-50"
          >
            {saving ? t("doctor.saving") : t("doctor.consultation.save")}
          </button>
          <button
            type="button"
            onClick={onNext}
            disabled={!nextAppointment}
            className="flex min-h-16 flex-1 items-center justify-between gap-4 rounded-2xl bg-[#1b3a6b] px-6 text-white disabled:opacity-50"
          >
            <span className="inline-flex items-center gap-2 text-[22px] font-extrabold">
              {t("doctor.consultation.next")}
              <span aria-hidden className="text-2xl">
                ←
              </span>
            </span>
            {nextAppointment ? (
              <span className="inline-flex items-center gap-2 text-[15px] font-semibold text-[#bcd2ea]">
                {nextAppointment.realNumber != null
                  ? t("doctor.realNumber", { number: nextAppointment.realNumber })
                  : t("doctor.tempNumber", {
                      number: nextAppointment.temporaryNumber,
                    })}
                {nextAppointment.type === "Urgent" ? (
                  <span className="rounded-md bg-[#e05c5c] px-2 py-0.5 text-xs font-extrabold text-white">
                    {t("doctor.typeUrgent")}
                  </span>
                ) : null}
              </span>
            ) : null}
          </button>
        </div>
      </div>

      {historyOpen ? (
        <HistoryDrawer
          context={context}
          onClose={onToggleHistory}
        />
      ) : null}
    </div>
  );
}

function PatientContext({
  context,
  historyOpen,
  onToggleHistory,
}: {
  context: ConsultationContext;
  historyOpen: boolean;
  onToggleHistory: () => void;
}) {
  const { t } = useTranslation();
  const age = ageFromDob(context.dateOfBirth);
  const displayNumber = context.realNumber ?? context.temporaryNumber;
  const name =
    context.fullName?.trim() ||
    context.patientLabel?.trim() ||
    t("doctor.consultation.unknownPatient");
  const lastVisit = context.history[0] ?? null;

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-col gap-3 rounded-2xl border border-border bg-card p-5">
        <div className="flex items-center gap-3.5">
          <div className="flex size-14 shrink-0 items-center justify-center rounded-2xl bg-[#eaf5f6] text-2xl font-extrabold text-foreground tabular-nums">
            {displayNumber}
          </div>
          <div className="flex flex-col gap-1.5">
            <div className="text-2xl font-extrabold leading-tight text-foreground">
              {name}
            </div>
            <div className="text-[15px] font-medium text-muted-foreground">
              {t("doctor.consultation.numberLabel", { number: displayNumber })}
              {age != null
                ? ` · ${t("doctor.consultation.age", { age })}`
                : ""}
            </div>
            {context.allergies?.trim() ? (
              <div className="mt-0.5 inline-flex items-center gap-2 self-start rounded-[10px] border border-[#e8b3b3] bg-[#fdf0f0] px-3 py-1.5">
                <span aria-hidden>🔴</span>
                <span className="text-sm font-extrabold text-[#c0424b]">
                  {t("doctor.consultation.allergy", {
                    value: context.allergies.trim(),
                  })}
                </span>
              </div>
            ) : null}
          </div>
        </div>
      </div>

      <div className="flex flex-col gap-3 rounded-2xl border border-border bg-card p-5">
        <span className="text-[13px] font-bold text-muted-foreground">
          {t("doctor.consultation.lastVisit")}
        </span>
        <p className="text-base font-medium leading-relaxed text-foreground">
          {lastVisit
            ? visitSummary(lastVisit)
            : t("doctor.consultation.noHistory")}
        </p>
        {context.history.length > 0 ? (
          <button
            type="button"
            onClick={onToggleHistory}
            aria-expanded={historyOpen}
            className="inline-flex h-10 items-center gap-2 self-start rounded-[10px] border border-[#b9e2e6] bg-[#eaf5f6] px-4 text-sm font-bold text-[#0f5a63]"
          >
            <span aria-hidden>📋</span>
            {t("doctor.consultation.allVisits", {
              count: context.history.length,
            })}
          </button>
        ) : null}
      </div>
    </div>
  );
}

function RecordEditor({
  draft,
  dirty,
  readOnly,
  onNotesChange,
  onLinesChange,
}: {
  draft: Draft;
  dirty: boolean;
  readOnly: boolean;
  onNotesChange: (notes: string) => void;
  onLinesChange: (lines: RxLine[]) => void;
}) {
  const { t } = useTranslation();

  const addLine = () =>
    onLinesChange([...draft.lines, { id: lineId(), text: "" }]);
  const updateLine = (id: string, text: string) =>
    onLinesChange(draft.lines.map((l) => (l.id === id ? { ...l, text } : l)));
  const removeLine = (id: string) =>
    onLinesChange(draft.lines.filter((l) => l.id !== id));

  return (
    <>
      <div className="flex items-center justify-between gap-3">
        <div className="flex items-center gap-2.5">
          <span aria-hidden className="text-lg">
            ✍️
          </span>
          <span className="text-lg font-extrabold text-foreground">
            {t("doctor.consultation.record")}
          </span>
          <span className="rounded-lg bg-[#eef3f7] px-2.5 py-0.5 text-sm font-semibold text-muted-foreground">
            {t("doctor.consultation.optional")}
          </span>
        </div>
        <span
          className="inline-flex items-center gap-1.5 text-[13px] font-semibold"
          style={{ color: dirty ? "#9fb3c8" : "#4caf82" }}
        >
          <span aria-hidden>💾</span>
          {dirty
            ? t("doctor.consultation.autosaving")
            : t("doctor.consultation.saved")}
        </span>
      </div>

      <textarea
        value={draft.notes}
        onChange={(e) => onNotesChange(e.target.value)}
        readOnly={readOnly}
        rows={6}
        placeholder={t("doctor.consultation.notePlaceholder")}
        className="cq-field resize-none text-[17px] leading-relaxed"
      />

      <div className="flex flex-col gap-2.5">
        <div className="flex items-center gap-2.5">
          <span aria-hidden className="text-lg">
            💊
          </span>
          <span className="text-base font-extrabold text-foreground">
            {t("doctor.consultation.prescription")}
          </span>
          <span className="rounded-lg bg-[#eef3f7] px-2.5 py-0.5 text-[13px] font-semibold text-muted-foreground">
            {t("doctor.consultation.rxReview")}
          </span>
        </div>

        {draft.lines.map((line, index) => (
          <div key={line.id} className="flex items-center gap-2.5">
            <div className="flex size-8 shrink-0 items-center justify-center rounded-lg bg-[#eaf5f6] text-[15px] font-extrabold text-[#0f5a63] tabular-nums">
              {index + 1}
            </div>
            <input
              value={line.text}
              onChange={(e) => updateLine(line.id, e.target.value)}
              readOnly={readOnly}
              placeholder={t("doctor.consultation.rxLinePlaceholder")}
              className="cq-field flex-1"
            />
            {!readOnly ? (
              <button
                type="button"
                onClick={() => removeLine(line.id)}
                aria-label={t("doctor.consultation.removeLine")}
                className="flex size-9 shrink-0 items-center justify-center rounded-lg border border-border bg-card text-muted-foreground"
              >
                ✕
              </button>
            ) : null}
          </div>
        ))}

        {!readOnly ? (
          <button
            type="button"
            onClick={addLine}
            className="inline-flex h-11 items-center gap-2 self-start rounded-xl border border-dashed border-[#b9e2e6] bg-[#eaf5f6] px-[18px] text-sm font-bold text-[#0f5a63]"
          >
            <span aria-hidden>➕</span>
            {draft.lines.length > 0
              ? t("doctor.consultation.rxAddMore")
              : t("doctor.consultation.rxAdd")}
          </button>
        ) : null}
      </div>
    </>
  );
}

function HistoryDrawer({
  context,
  onClose,
}: {
  context: ConsultationContext;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const name = context.fullName?.trim() || context.patientLabel?.trim() || "";

  return (
    <div className="absolute inset-0 z-10">
      <button
        type="button"
        aria-label={t("doctor.consultation.closeHistory")}
        onClick={onClose}
        className="absolute inset-0 bg-[rgba(20,41,77,0.28)]"
      />
      <aside className="absolute inset-y-0 end-0 flex w-[min(420px,90%)] flex-col gap-3.5 overflow-auto border-s border-border bg-card p-6 shadow-2xl">
        <div className="flex items-center justify-between gap-3">
          <div>
            <div className="text-lg font-extrabold text-foreground">
              {t("doctor.consultation.allVisitsTitle")}
            </div>
            <div className="text-[13px] font-medium text-muted-foreground">
              {name ? `${name} · ` : ""}
              {t("doctor.consultation.visitsCount", {
                count: context.history.length,
              })}
            </div>
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label={t("doctor.consultation.closeHistory")}
            className="flex size-10 items-center justify-center rounded-[10px] border border-border bg-card text-lg text-muted-foreground"
          >
            ✕
          </button>
        </div>
        <div className="flex flex-col gap-2.5">
          {context.history.map((visit) => (
            <div
              key={visit.visitId}
              className="rounded-xl border border-border p-4"
            >
              <div className="text-sm font-bold text-muted-foreground">
                {formatVisitDate(visit.date)}
              </div>
              <div className="mt-1 text-base font-medium leading-relaxed text-foreground">
                {visitSummary(visit)}
              </div>
            </div>
          ))}
        </div>
      </aside>
    </div>
  );
}

function WaitingList({
  rows,
  activeId,
  onSelect,
}: {
  rows: DoctorAppointment[];
  activeId: string | null;
  onSelect: (appointment: DoctorAppointment) => void;
}) {
  const { t } = useTranslation();
  if (rows.length === 0) return null;

  return (
    <div className="cq-section">
      <h2 className="cq-section-title">{t("doctor.consultation.waitingList")}</h2>
      <ul className="flex flex-wrap gap-2">
        {rows.map((row) => {
          const isActive = row.appointmentId === activeId;
          return (
            <li key={row.appointmentId}>
              <button
                type="button"
                onClick={() => onSelect(row)}
                aria-pressed={isActive}
                className={`cq-touch-btn inline-flex items-center gap-2 rounded-xl border px-3 py-2 text-sm font-semibold tabular-nums ${
                  isActive
                    ? "border-transparent bg-[#1b3a6b] text-white"
                    : "border-border bg-card text-foreground"
                }`}
              >
                {row.realNumber != null
                  ? t("doctor.realNumber", { number: row.realNumber })
                  : t("doctor.tempNumber", { number: row.temporaryNumber })}
                {row.type === "Urgent" ? (
                  <span
                    className={`rounded-md px-1.5 py-0.5 text-[11px] font-extrabold ${
                      isActive
                        ? "bg-white/20 text-white"
                        : "bg-[#fdf0f0] text-[#c0424b]"
                    }`}
                  >
                    {t("doctor.typeUrgent")}
                  </span>
                ) : null}
              </button>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

function PauseDialog({
  busy,
  onCancel,
  onConfirm,
}: {
  busy: boolean;
  onCancel: () => void;
  onConfirm: (reason: string) => void;
}) {
  const { t } = useTranslation();
  const titleId = useId();
  const [reason, setReason] = useState("");
  const [error, setError] = useState<string | null>(null);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    inputRef.current?.focus();
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape" && !busy) onCancel();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [busy, onCancel]);

  const submit = () => {
    if (!reason.trim()) {
      setError(t("doctor.pauseReasonRequired"));
      return;
    }
    onConfirm(reason.trim());
  };

  return (
    <div
      className="cq-confirm-backdrop"
      role="presentation"
      onClick={() => {
        if (!busy) onCancel();
      }}
    >
      <div
        role="alertdialog"
        aria-modal="true"
        aria-labelledby={titleId}
        className="cq-confirm-panel"
        onClick={(event) => event.stopPropagation()}
      >
        <h2 id={titleId} className="text-lg font-semibold text-foreground">
          {t("doctor.confirmPauseTitle")}
        </h2>
        <label className="cq-label">
          <span>{t("doctor.pauseReason")}</span>
          <input
            ref={inputRef}
            value={reason}
            onChange={(e) => {
              setReason(e.target.value);
              if (error) setError(null);
            }}
            className="cq-field"
            aria-invalid={error ? true : undefined}
          />
          {error ? (
            <span className="text-xs text-destructive">{error}</span>
          ) : null}
        </label>
        <div className="flex flex-wrap justify-end gap-2">
          <Button
            type="button"
            variant="outline"
            disabled={busy}
            onClick={onCancel}
          >
            {t("doctor.confirmCancel")}
          </Button>
          <Button
            type="button"
            variant="destructive"
            disabled={busy}
            onClick={submit}
          >
            {busy ? t("doctor.confirmWorking") : t("doctor.pause")}
          </Button>
        </div>
      </div>
    </div>
  );
}

function visitSummary(visit: ConsultationVisit): string {
  const meds = visit.prescriptions.map((p) => p.drug).filter(Boolean);
  const parts = [visit.diagnosis?.trim(), visit.notes?.trim()].filter(Boolean);
  const base = parts.join(" — ");
  if (meds.length > 0) {
    return base ? `${base} · ${meds.join("، ")}` : meds.join("، ");
  }
  return base || "—";
}

function formatVisitDate(iso: string): string {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return iso;
  return new Intl.DateTimeFormat("ar-EG", {
    year: "numeric",
    month: "long",
    day: "numeric",
  }).format(date);
}
