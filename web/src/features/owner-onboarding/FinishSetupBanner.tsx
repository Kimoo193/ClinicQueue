import { useQuery } from "@tanstack/react-query";
import { Link } from "react-router";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import { useActiveClinic } from "@/features/auth/AuthProvider";
import { getClinicSettings } from "@/features/owner-settings/api";

/** Owner-home prompt shown until `Clinic.OnboardingCompletedAt` is set. */
export function FinishSetupBanner() {
  const { t } = useTranslation();
  const { id: clinicId } = useActiveClinic();
  const settingsQuery = useQuery({
    queryKey: ["owner-settings", clinicId],
    queryFn: () => getClinicSettings(clinicId),
  });

  if (!settingsQuery.data || settingsQuery.data.onboardingCompletedAt) return null;

  return (
    <aside className="cq-banner-warning flex flex-wrap items-center gap-3" aria-label={t("onboarding.bannerTitle")}>
      <div className="flex-1">
        <p className="font-semibold">{t("onboarding.bannerTitle")}</p>
        <p className="text-sm">{t("onboarding.bannerBody")}</p>
      </div>
      <Button asChild>
        <Link to="/owner/onboarding">{t("onboarding.bannerCta")}</Link>
      </Button>
    </aside>
  );
}
