import { useState, type SyntheticEvent } from "react";
import { Link, useNavigate, useSearchParams } from "react-router";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";

import { useAuth } from "./AuthProvider";

export function RegisterPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const { register, login } = useAuth();

  const preselectedClinicId = searchParams.get("clinicId") ?? undefined;

  const [emailOrPhone, setEmailOrPhone] = useState("");
  const [password, setPassword] = useState("");
  const [acceptTerms, setAcceptTerms] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);

  const onSubmit = async (event: SyntheticEvent) => {
    event.preventDefault();
    if (!acceptTerms) {
      setError(t("auth.acceptTermsRequired"));
      return;
    }
    setError(null);
    setPending(true);
    try {
      await register(emailOrPhone, password, preselectedClinicId, acceptTerms);
      const result = await login(emailOrPhone, password, preselectedClinicId);
      if (result.kind === "choose-clinic") {
        void navigate("/login", { replace: true });
        return;
      }
      if (result.kind === "find-clinic") {
        void navigate("/find-clinic", { replace: true });
        return;
      }
      void navigate(result.homePath, { replace: true });
    } catch (err) {
      setError(err instanceof Error ? err.message : t("auth.registerFailed"));
    } finally {
      setPending(false);
    }
  };

  return (
    <section className="cq-page mx-auto max-w-md">
      <header className="cq-page-header">
        <p className="cq-brand-mark">{t("app.name")}</p>
        <h1 className="cq-page-title">{t("auth.registerTitle")}</h1>
        <p className="cq-page-subtitle">{t("auth.registerSubtitle")}</p>
      </header>

      <form onSubmit={(e) => void onSubmit(e)} className="cq-section gap-4">
        <label className="cq-label">
          <span>{t("auth.emailOrPhone")}</span>
          <input
            type="text"
            autoComplete="username"
            value={emailOrPhone}
            onChange={(e) => { setEmailOrPhone(e.target.value); }}
            className="cq-field"
            required
          />
        </label>
        <label className="cq-label">
          <span>{t("auth.password")}</span>
          <input
            type="password"
            autoComplete="new-password"
            value={password}
            onChange={(e) => { setPassword(e.target.value); }}
            className="cq-field"
            minLength={8}
            required
          />
        </label>
        <p className="text-xs text-muted-foreground">{t("auth.passwordHint")}</p>

        <div className="cq-check items-start">
          <input
            id="accept-terms"
            type="checkbox"
            checked={acceptTerms}
            onChange={(e) => { setAcceptTerms(e.target.checked); }}
            aria-required="true"
            className="mt-0.5"
          />
          <label htmlFor="accept-terms">
            {t("auth.acceptTermsPrefix")}{" "}
            <Link
              to="/terms"
              target="_blank"
              rel="noopener noreferrer"
              aria-label={`${t("auth.termsLink")} ${t("auth.acceptTermsNewTab")}`}
              className="text-primary underline-offset-2 hover:underline"
            >
              {t("auth.termsLink")}
            </Link>{" "}
            {t("auth.acceptTermsAnd")}{" "}
            <Link
              to="/privacy"
              target="_blank"
              rel="noopener noreferrer"
              aria-label={`${t("auth.privacyLink")} ${t("auth.acceptTermsNewTab")}`}
              className="text-primary underline-offset-2 hover:underline"
            >
              {t("auth.privacyLink")}
            </Link>
          </label>
        </div>

        {error ? (
          <p className="cq-alert" role="alert">
            {error}
          </p>
        ) : null}

        <Button type="submit" disabled={pending || !acceptTerms} className="w-full">
          {pending ? t("auth.registering") : t("auth.register")}
        </Button>
      </form>

      <p className="mt-4 text-sm text-muted-foreground">
        {t("auth.hasAccount")}{" "}
        <Link
          to={
            preselectedClinicId
              ? `/login?clinicId=${encodeURIComponent(preselectedClinicId)}`
              : "/login"
          }
          className="text-primary underline-offset-2 hover:underline"
        >
          {t("auth.loginLink")}
        </Link>
      </p>
    </section>
  );
}
