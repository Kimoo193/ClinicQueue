import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type SyntheticEvent } from "react";
import { useTranslation } from "react-i18next";

import {
  getClinicSettings,
  patchClinicSettings,
  type ClinicSettings,
} from "@/features/owner-settings/api";

import {
  WEEK_DAYS,
  invalidWorkingDays,
  parseWorkingHours,
  serializeWorkingHours,
  type WeekDay,
  type WeeklyHours,
} from "./onboardingState";
import { StepActions } from "./ProfileStep";
import type { StepProps } from "./stepTypes";

type PriorityMode = ClinicSettings["priorityMode"];

/** Step 2: working days/hours (stored as `WorkingHoursJson`) and the queue rules. */
export function RulesStep({ clinicId, onSaved, onBack, onSkip }: StepProps) {
  const { t } = useTranslation();
  const settingsQuery = useQuery({
    queryKey: ["owner-settings", clinicId],
    queryFn: () => getClinicSettings(clinicId),
  });

  if (settingsQuery.isError) {
    return (
      <p className="cq-alert" role="alert">
        {t("ownerSettings.loadError")}
      </p>
    );
  }
  if (!settingsQuery.data) {
    return <p className="cq-status">{t("ownerSettings.loading")}</p>;
  }
  return (
    <RulesForm
      initial={settingsQuery.data.settings}
      clinicId={clinicId}
      onSaved={onSaved}
      onBack={onBack}
      onSkip={onSkip}
    />
  );
}

function RulesForm({
  initial,
  clinicId,
  onSaved,
  onBack,
  onSkip,
}: StepProps & { initial: ClinicSettings }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [hours, setHours] = useState<WeeklyHours>(() => parseWorkingHours(initial.workingHoursJson));
  const [priorityMode, setPriorityMode] = useState<PriorityMode>(initial.priorityMode);
  const [urgentRatio, setUrgentRatio] = useState(initial.urgentRatio);
  const [headToClinicThreshold, setHeadToClinicThreshold] = useState(initial.headToClinicThreshold);
  const [repeatedAbsenceThreshold, setRepeatedAbsenceThreshold] = useState(
    initial.repeatedAbsenceThreshold,
  );
  const [error, setError] = useState<string | null>(null);

  const badDays = invalidWorkingDays(hours);

  const save = useMutation({
    mutationFn: () =>
      patchClinicSettings(clinicId, {
        workingHoursJson: serializeWorkingHours(hours),
        priorityMode,
        urgentRatio,
        headToClinicThreshold,
        repeatedAbsenceThreshold,
      }),
    onSuccess: async () => {
      setError(null);
      await queryClient.invalidateQueries({ queryKey: ["owner-settings"] });
      onSaved();
    },
    onError: (e: Error) => { setError(e.message); },
  });

  const setDay = (day: WeekDay, patch: Partial<WeeklyHours[WeekDay]>) => {
    setHours((current) => ({ ...current, [day]: { ...current[day], ...patch } }));
  };

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (badDays.length > 0) {
      setError(t("onboarding.rules.hoursInvalid"));
      return;
    }
    save.mutate();
  };

  return (
    <form onSubmit={onSubmit} className="flex flex-col gap-4">
      <fieldset className="flex flex-col gap-2">
        <legend className="cq-section-title">{t("onboarding.rules.hoursTitle")}</legend>
        <p className="text-sm text-muted-foreground">{t("onboarding.rules.hoursHint")}</p>
        {WEEK_DAYS.map((day) => {
          const h = hours[day];
          const invalid = badDays.includes(day);
          return (
            <div key={day} className="flex flex-wrap items-center gap-2">
              <label className="cq-check w-28">
                <input
                  type="checkbox"
                  checked={h.enabled}
                  onChange={(e) => { setDay(day, { enabled: e.target.checked }); }}
                />
                <span>{t(`onboarding.days.${day}`)}</span>
              </label>
              <input
                type="time"
                dir="ltr"
                aria-label={`${t(`onboarding.days.${day}`)} ${t("onboarding.rules.opens")}`}
                value={h.open}
                disabled={!h.enabled}
                onChange={(e) => { setDay(day, { open: e.target.value }); }}
                className="cq-field w-32"
              />
              <span aria-hidden="true">–</span>
              <input
                type="time"
                dir="ltr"
                aria-label={`${t(`onboarding.days.${day}`)} ${t("onboarding.rules.closes")}`}
                aria-invalid={invalid}
                value={h.close}
                disabled={!h.enabled}
                onChange={(e) => { setDay(day, { close: e.target.value }); }}
                className="cq-field w-32"
              />
            </div>
          );
        })}
      </fieldset>

      <fieldset className="flex flex-col gap-3 border-t border-divider pt-4">
        <legend className="cq-section-title">{t("ownerSettings.opsTitle")}</legend>
        <label className="cq-label">
          <span>{t("ownerSettings.priorityMode")}</span>
          <select
            value={priorityMode}
            onChange={(e) => { setPriorityMode(e.target.value as PriorityMode); }}
            className="cq-field"
          >
            <option value="RequestWithApproval">
              {t("ownerSettings.priorityModeRequestWithApproval")}
            </option>
            <option value="ReceptionOnly">{t("ownerSettings.priorityModeReceptionOnly")}</option>
            <option value="NormalOnly">{t("ownerSettings.priorityModeNormalOnly")}</option>
          </select>
          <span className="text-xs text-muted-foreground">{t("ownerSettings.priorityModeHint")}</span>
        </label>
        <NumberField
          label={t("ownerSettings.urgentRatio")}
          hint={t("ownerSettings.urgentRatioHint")}
          value={urgentRatio}
          min={1}
          max={10}
          onChange={setUrgentRatio}
        />
        <NumberField
          label={t("ownerSettings.headToClinicThreshold")}
          hint={t("ownerSettings.headToClinicThresholdHint")}
          value={headToClinicThreshold}
          min={1}
          max={50}
          onChange={setHeadToClinicThreshold}
        />
        <NumberField
          label={t("ownerSettings.repeatedAbsenceThreshold")}
          value={repeatedAbsenceThreshold}
          min={1}
          max={20}
          onChange={setRepeatedAbsenceThreshold}
        />
      </fieldset>

      {error ? (
        <p className="cq-alert" role="alert">
          {error}
        </p>
      ) : null}

      <StepActions
        pending={save.isPending}
        onBack={onBack}
        onSkip={onSkip}
        submitLabel={t("onboarding.saveAndContinue")}
      />
    </form>
  );
}

function NumberField({
  label,
  hint,
  value,
  min,
  max,
  onChange,
}: {
  label: string;
  hint?: string;
  value: number;
  min: number;
  max: number;
  onChange: (v: number) => void;
}) {
  return (
    <label className="cq-label">
      <span>{label}</span>
      <input
        type="number"
        min={min}
        max={max}
        required
        value={value}
        onChange={(e) => { onChange(Number(e.target.value)); }}
        className="cq-field"
      />
      {hint ? <span className="text-xs text-muted-foreground">{hint}</span> : null}
    </label>
  );
}
