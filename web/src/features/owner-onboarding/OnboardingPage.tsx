import { useTranslation } from "react-i18next";
import { useNavigate, useSearchParams } from "react-router";

import { useActiveClinic } from "@/features/auth/AuthProvider";

import {
  ONBOARDING_STEPS,
  type OnboardingStepId,
  clampStepIndex,
  stepIndexFromParam,
  stepProgress,
} from "./onboardingState";
import { ProfileStep } from "./ProfileStep";
import { RulesStep } from "./RulesStep";
import { ShareStep } from "./ShareStep";
import { StaffStep } from "./StaffStep";

function stepIdAt(index: number): OnboardingStepId {
  return ONBOARDING_STEPS[clampStepIndex(index)] ?? "profile";
}

/** New-clinic setup wizard. The current step lives in `?step=` so a reload resumes where the owner was. */
export function OnboardingPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { id: clinicId } = useActiveClinic();
  const [params, setParams] = useSearchParams();

  const index = stepIndexFromParam(params.get("step"));
  const progress = stepProgress(index);
  const currentStepId = stepIdAt(index);
  const goTo = (next: number) => {
    setParams({ step: stepIdAt(next) }, { replace: true });
  };
  const next = () => { goTo(index + 1); };
  const back = index > 0 ? () => { goTo(index - 1); } : undefined;
  const stepProps = { clinicId, onSaved: next, onSkip: next, onBack: back };

  return (
    <section className="cq-page mx-auto max-w-2xl" aria-labelledby="onboarding-title">
      <header className="cq-page-header">
        <h1 id="onboarding-title" className="cq-page-title">
          {t("onboarding.title")}
        </h1>
        <p className="cq-page-subtitle">{t("onboarding.subtitle")}</p>
      </header>

      <nav aria-label={t("onboarding.progressLabel")}>
        <ol className="mb-2 flex flex-wrap gap-x-4 gap-y-1 text-sm">
          {ONBOARDING_STEPS.map((id, i) => (
            <li
              key={id}
              aria-current={i === index ? "step" : undefined}
              className={i === index ? "font-semibold text-primary" : "text-muted-foreground"}
            >
              <button
                type="button"
                className="underline-offset-2 hover:underline"
                onClick={() => { goTo(i); }}
              >
                {String(i + 1)}. {t(`onboarding.steps.${id}`)}
              </button>
            </li>
          ))}
        </ol>
        <div
          role="progressbar"
          aria-valuemin={1}
          aria-valuemax={progress.total}
          aria-valuenow={progress.current}
          aria-valuetext={t("onboarding.progress", {
            current: progress.current,
            total: progress.total,
          })}
          className="h-2 w-full overflow-hidden rounded-full bg-muted"
        >
          <div className="h-full bg-primary" style={{ width: `${String(progress.percent)}%` }} />
        </div>
      </nav>

      <div className="cq-section mt-4">
        <h2 className="cq-section-title">{t(`onboarding.steps.${currentStepId}`)}</h2>
        {index === 0 ? <ProfileStep {...stepProps} /> : null}
        {index === 1 ? <RulesStep {...stepProps} /> : null}
        {index === 2 ? <StaffStep {...stepProps} /> : null}
        {index === 3 ? (
          <ShareStep
            clinicId={clinicId}
            onBack={back}
            onFinished={() => { void navigate("/owner/reports", { replace: true }); }}
          />
        ) : null}
      </div>
    </section>
  );
}
