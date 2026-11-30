import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type SyntheticEvent } from "react";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import {
  getClinicBranding,
  getClinicSettings,
  patchClinicBranding,
  patchClinicSettings,
} from "@/features/owner-settings/api";

import { normalizeHexColor } from "./onboardingState";
import type { StepProps } from "./stepTypes";

const FALLBACK_TIMEZONES = ["Africa/Cairo", "Asia/Riyadh", "Asia/Dubai", "Europe/London", "UTC"];

function timezoneOptions(): string[] {
  try {
    const supported = (
      Intl as unknown as { supportedValuesOf?: (key: string) => string[] }
    ).supportedValuesOf?.("timeZone");
    return supported && supported.length > 0 ? supported : FALLBACK_TIMEZONES;
  } catch {
    return FALLBACK_TIMEZONES;
  }
}

/** Step 1: clinic profile (name, specialty, timezone) + branding (logo, colours). */
export function ProfileStep({ clinicId, onSaved, onBack, onSkip }: StepProps) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();

  const brandingQuery = useQuery({
    queryKey: ["owner-branding", clinicId],
    queryFn: () => getClinicBranding(clinicId),
  });
  const settingsQuery = useQuery({
    queryKey: ["owner-settings", clinicId],
    queryFn: () => getClinicSettings(clinicId),
  });

  if (brandingQuery.isError || settingsQuery.isError) {
    return (
      <p className="cq-alert" role="alert">
        {t("ownerSettings.loadError")}
      </p>
    );
  }
  if (!brandingQuery.data || !settingsQuery.data) {
    return <p className="cq-status">{t("ownerSettings.loading")}</p>;
  }

  const { profile, branding } = brandingQuery.data;
  return (
    <ProfileForm
      // Re-seed the form if the server copy changes (e.g. after navigating Back).
      key={`${profile.name}|${profile.specialty}|${settingsQuery.data.settings.timezone}|${branding.logoUrl ?? ""}|${branding.primaryColor ?? ""}|${branding.secondaryColor ?? ""}`}
      initial={{
        name: profile.name,
        specialty: profile.specialty,
        timezone: settingsQuery.data.settings.timezone,
        logoUrl: branding.logoUrl ?? "",
        primaryColor: branding.primaryColor ?? "",
        secondaryColor: branding.secondaryColor ?? "",
      }}
      clinicId={clinicId}
      queryClient={queryClient}
      onSaved={onSaved}
      onBack={onBack}
      onSkip={onSkip}
    />
  );
}

type Initial = {
  name: string;
  specialty: string;
  timezone: string;
  logoUrl: string;
  primaryColor: string;
  secondaryColor: string;
};

function ProfileForm({
  initial,
  clinicId,
  queryClient,
  onSaved,
  onBack,
  onSkip,
}: StepProps & {
  initial: Initial;
  queryClient: ReturnType<typeof useQueryClient>;
}) {
  const { t } = useTranslation();
  const [name, setName] = useState(initial.name);
  const [specialty, setSpecialty] = useState(initial.specialty);
  const [timezone, setTimezone] = useState(initial.timezone || "Africa/Cairo");
  const [logoUrl, setLogoUrl] = useState(initial.logoUrl);
  const [primaryColor, setPrimaryColor] = useState(initial.primaryColor);
  const [secondaryColor, setSecondaryColor] = useState(initial.secondaryColor);
  const [error, setError] = useState<string | null>(null);

  const save = useMutation({
    mutationFn: async () => {
      const primary = primaryColor.trim() ? normalizeHexColor(primaryColor) : null;
      const secondary = secondaryColor.trim() ? normalizeHexColor(secondaryColor) : null;
      if ((primaryColor.trim() && !primary) || (secondaryColor.trim() && !secondary)) {
        throw new Error(t("onboarding.profile.colorInvalid"));
      }
      await patchClinicBranding(clinicId, {
        name: name.trim(),
        specialty: specialty.trim(),
        logoUrl: logoUrl.trim() || null,
        primaryColor: primary,
        secondaryColor: secondary,
      });
      await patchClinicSettings(clinicId, {
        timezone: timezone.trim() || "Africa/Cairo",
      });
    },
    onSuccess: async () => {
      setError(null);
      await queryClient.invalidateQueries({ queryKey: ["owner-branding"] });
      await queryClient.invalidateQueries({ queryKey: ["owner-settings"] });
      onSaved();
    },
    onError: (e: Error) => { setError(e.message); },
  });

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    save.mutate();
  };

  return (
    <form onSubmit={onSubmit} className="flex flex-col gap-4">
      <label className="cq-label">
        <span>{t("onboarding.profile.name")}</span>
        <input
          type="text"
          required
          maxLength={200}
          value={name}
          onChange={(e) => { setName(e.target.value); }}
          className="cq-field"
        />
      </label>
      <label className="cq-label">
        <span>{t("onboarding.profile.specialty")}</span>
        <input
          type="text"
          required
          maxLength={200}
          value={specialty}
          onChange={(e) => { setSpecialty(e.target.value); }}
          className="cq-field"
        />
      </label>
      <label className="cq-label">
        <span>{t("ownerSettings.timezone")}</span>
        <input
          type="text"
          list="onboarding-timezones"
          required
          dir="ltr"
          value={timezone}
          onChange={(e) => { setTimezone(e.target.value); }}
          className="cq-field"
        />
        <datalist id="onboarding-timezones">
          {timezoneOptions().map((tz) => (
            <option key={tz} value={tz} />
          ))}
        </datalist>
        <span className="text-xs text-muted-foreground">{t("onboarding.profile.timezoneHint")}</span>
      </label>

      <fieldset className="flex flex-col gap-3 border-t border-divider pt-4">
        <legend className="cq-section-title">{t("ownerSettings.brandingTitle")}</legend>
        <label className="cq-label">
          <span>{t("ownerSettings.logoUrl")}</span>
          <input
            type="url"
            dir="ltr"
            value={logoUrl}
            onChange={(e) => { setLogoUrl(e.target.value); }}
            className="cq-field"
            placeholder="https://"
          />
          <span className="text-xs text-muted-foreground">{t("onboarding.profile.logoHint")}</span>
        </label>
        <ColorField
          label={t("ownerSettings.primaryColor")}
          value={primaryColor}
          onChange={setPrimaryColor}
          placeholder="#1B3A6B"
        />
        <ColorField
          label={t("ownerSettings.secondaryColor")}
          value={secondaryColor}
          onChange={setSecondaryColor}
          placeholder="#5BB8C1"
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

function ColorField({
  label,
  value,
  onChange,
  placeholder,
}: {
  label: string;
  value: string;
  onChange: (v: string) => void;
  placeholder: string;
}) {
  const normalized = normalizeHexColor(value);
  return (
    <label className="cq-label">
      <span>{label}</span>
      <span className="flex items-center gap-2">
        <input
          type="color"
          aria-hidden="true"
          tabIndex={-1}
          value={normalized ?? "#000000"}
          onChange={(e) => { onChange(e.target.value); }}
          className="h-10 w-12 shrink-0 cursor-pointer rounded-md border border-input bg-card p-1"
        />
        <input
          type="text"
          dir="ltr"
          value={value}
          onChange={(e) => { onChange(e.target.value); }}
          className="cq-field w-full"
          placeholder={placeholder}
          maxLength={32}
        />
      </span>
    </label>
  );
}

/** Back / Skip / Save&Continue row shared by the form steps. */
export function StepActions({
  pending,
  onBack,
  onSkip,
  submitLabel,
  submitDisabled,
}: {
  pending: boolean;
  onBack?: () => void;
  onSkip: () => void;
  submitLabel: string;
  submitDisabled?: boolean;
}) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-wrap items-center gap-2 border-t border-divider pt-4">
      {onBack ? (
        <Button type="button" variant="outline" onClick={onBack} disabled={pending}>
          {t("onboarding.back")}
        </Button>
      ) : null}
      <Button type="button" variant="ghost" onClick={onSkip} disabled={pending}>
        {t("onboarding.skip")}
      </Button>
      <Button type="submit" className="ms-auto" disabled={pending || submitDisabled}>
        {pending ? t("ownerSettings.saving") : submitLabel}
      </Button>
    </div>
  );
}
