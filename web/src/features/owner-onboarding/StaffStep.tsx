import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type SyntheticEvent } from "react";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";

import { SetupCodeCard } from "@/features/staff-setup/SetupCodeCard";
import { inviteNoticeKey } from "@/features/staff-setup/setupCode";

import {
  inviteStaff,
  listStaff,
  regenerateSetupCode,
  revokeStaff,
  type StaffKind,
  type StaffSetupCode,
} from "./api";
import type { StepProps } from "./stepTypes";

/** Step 3: invite receptionist(s) and the doctor through the existing membership endpoints. */
export function StaffStep({ clinicId, onSaved, onBack, onSkip }: StepProps) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-col gap-6">
      <p className="text-sm text-muted-foreground">{t("onboarding.staff.hint")}</p>
      <StaffSection clinicId={clinicId} kind="receptionists" />
      <StaffSection clinicId={clinicId} kind="doctors" />
      <div className="flex flex-wrap items-center gap-2 border-t border-divider pt-4">
        {onBack ? (
          <Button type="button" variant="outline" onClick={onBack}>
            {t("onboarding.back")}
          </Button>
        ) : null}
        <Button type="button" variant="ghost" onClick={onSkip}>
          {t("onboarding.skip")}
        </Button>
        <Button type="button" className="ms-auto" onClick={onSaved}>
          {t("onboarding.next")}
        </Button>
      </div>
    </div>
  );
}

function StaffSection({ clinicId, kind }: { clinicId: string; kind: StaffKind }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [email, setEmail] = useState("");
  const [name, setName] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [issued, setIssued] = useState<{ label: string; code: StaffSetupCode } | null>(null);
  const queryKey = ["onboarding-staff", clinicId, kind];

  const list = useQuery({ queryKey, queryFn: () => listStaff(clinicId, kind) });

  const invite = useMutation({
    mutationFn: () => inviteStaff(clinicId, kind, { email: email.trim(), name: name.trim() }),
    onSuccess: async (result) => {
      setError(null);
      const noticeKey = inviteNoticeKey(result);
      setNotice(noticeKey ? t(noticeKey) : null);
      setIssued(
        result.setupRequired && result.setupToken && result.setupLink && result.setupExpiresAt
          ? {
              label: email.trim(),
              code: {
                setupToken: result.setupToken,
                setupLink: result.setupLink,
                setupExpiresAt: result.setupExpiresAt,
              },
            }
          : null,
      );
      setEmail("");
      setName("");
      await queryClient.invalidateQueries({ queryKey });
    },
    onError: (e: Error) => { setError(e.message); },
  });

  const revoke = useMutation({
    mutationFn: (membershipId: string) => revokeStaff(clinicId, kind, membershipId),
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey }); },
    onError: (e: Error) => { setError(e.message); },
  });

  const regenerate = useMutation({
    mutationFn: (m: { membershipId: string; label: string }) =>
      regenerateSetupCode(clinicId, kind, m.membershipId).then((code) => ({ label: m.label, code })),
    onSuccess: (result) => {
      setError(null);
      setIssued(result);
    },
    onError: (e: Error) => { setError(e.message); },
  });

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    invite.mutate();
  };

  const prefix = `onboarding.staff.${kind}`;
  return (
    <section className="flex flex-col gap-3" aria-labelledby={`staff-${kind}`}>
      <h3 id={`staff-${kind}`} className="cq-section-title">
        {t(`${prefix}.title`)}
      </h3>
      {list.isError ? (
        <p className="cq-alert" role="alert">
          {t("onboarding.staff.loadError")}
        </p>
      ) : list.data && list.data.length > 0 ? (
        <ul className="flex flex-col gap-1">
          {list.data
            .filter((m) => m.status !== "Restricted")
            .map((m) => (
              <li key={m.membershipId} className="flex items-center justify-between gap-2 text-sm">
                <span>
                  <span dir="ltr">{m.emailOrPhone}</span>
                  {m.setupPending ? (
                    <span className="ms-2 text-xs text-muted-foreground">{t("staffSetup.pending")}</span>
                  ) : null}
                </span>
                {m.setupPending ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={regenerate.isPending}
                    onClick={() => { regenerate.mutate({ membershipId: m.membershipId, label: m.emailOrPhone }); }}
                  >
                    {t("staffSetup.regenerate")}
                  </Button>
                ) : null}
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  disabled={revoke.isPending}
                  onClick={() => { revoke.mutate(m.membershipId); }}
                >
                  {t("onboarding.staff.remove")}
                </Button>
              </li>
            ))}
        </ul>
      ) : (
        <p className="text-sm text-muted-foreground">{t("onboarding.staff.none")}</p>
      )}
      <form onSubmit={onSubmit} className="flex flex-col gap-2 sm:flex-row sm:items-end">
        <label className="cq-label flex-1">
          <span>{t("ownerReports.inviteName")}</span>
          <input
            type="text"
            required
            value={name}
            onChange={(e) => { setName(e.target.value); }}
            className="cq-field"
          />
        </label>
        <label className="cq-label flex-1">
          <span>{t("ownerReports.inviteEmail")}</span>
          <input
            type="email"
            dir="ltr"
            required
            value={email}
            onChange={(e) => { setEmail(e.target.value); }}
            className="cq-field"
          />
        </label>
        <Button type="submit" variant="outline" disabled={invite.isPending}>
          {t(`${prefix}.invite`)}
        </Button>
      </form>
      {error ? (
        <p className="cq-alert" role="alert">
          {error}
        </p>
      ) : null}
      {notice ? (
        <p className="text-sm text-muted-foreground" role="status">
          {notice}
        </p>
      ) : null}
      {issued ? (
        <SetupCodeCard
          staffLabel={issued.label}
          code={issued.code}
          onDismiss={() => { setIssued(null); }}
        />
      ) : null}
    </section>
  );
}

