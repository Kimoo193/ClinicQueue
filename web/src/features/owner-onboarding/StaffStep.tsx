import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";

import { StaffInvitationsPanel } from "@/features/staff-invitations/StaffInvitationsPanel";

import { listStaff, revokeStaff, type StaffKind } from "./api";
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
  const [error, setError] = useState<string | null>(null);
  const queryKey = ["onboarding-staff", clinicId, kind];

  const list = useQuery({ queryKey, queryFn: () => listStaff(clinicId, kind) });

  const revoke = useMutation({
    mutationFn: (membershipId: string) => revokeStaff(clinicId, kind, membershipId),
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey }); },
    onError: (e: Error) => { setError(e.message); },
  });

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
                <span dir="ltr">{m.emailOrPhone}</span>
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
      {error ? (
        <p className="cq-alert" role="alert">
          {error}
        </p>
      ) : null}
      <StaffInvitationsPanel clinicId={clinicId} kind={kind} />
    </section>
  );
}
