import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import { ClinicShareCard } from "@/features/owner-settings/ClinicShareCard";
import { completeClinicOnboarding, getClinicSettings } from "@/features/owner-settings/api";

import type { StepProps } from "./stepTypes";

/** Step 4: QR + join link (shared component), and "finish setup". */
export function ShareStep({
  clinicId,
  onBack,
  onFinished,
}: Pick<StepProps, "clinicId" | "onBack"> & { onFinished: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const settingsQuery = useQuery({
    queryKey: ["owner-settings", clinicId],
    queryFn: () => getClinicSettings(clinicId),
  });

  const finish = useMutation({
    mutationFn: () => completeClinicOnboarding(clinicId),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["owner-settings"] });
      onFinished();
    },
  });

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-muted-foreground">{t("ownerSettings.qrHint")}</p>
      <ClinicShareCard clinicId={clinicId} fallbackSlug={settingsQuery.data?.subdomainSlug} />
      {finish.isError ? (
        <p className="cq-alert" role="alert">
          {finish.error.message}
        </p>
      ) : null}
      <div className="flex flex-wrap items-center gap-2 border-t border-divider pt-4">
        {onBack ? (
          <Button type="button" variant="outline" onClick={onBack} disabled={finish.isPending}>
            {t("onboarding.back")}
          </Button>
        ) : null}
        <Button
          type="button"
          className="ms-auto"
          disabled={finish.isPending}
          onClick={() => { finish.mutate(); }}
        >
          {finish.isPending ? t("ownerSettings.saving") : t("onboarding.finish")}
        </Button>
      </div>
    </div>
  );
}
