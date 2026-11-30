import { useState, type SyntheticEvent } from "react";
import { Link, useNavigate, useSearchParams } from "react-router";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import { staffSetupRequest } from "@/features/auth/api";
import { TermsAcceptField } from "@/features/legal/TermsAcceptField";

/** Public page an invited receptionist/doctor opens from the owner's link: set password + accept Terms. */
export function SetupPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const token = searchParams.get("token")?.trim() ?? "";

  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [acceptTerms, setAcceptTerms] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);

  const onSubmit = async (event: SyntheticEvent) => {
    event.preventDefault();
    if (password !== confirm) {
      setError(t("staffSetup.page.mismatch"));
      return;
    }
    if (!acceptTerms) {
      setError(t("auth.acceptTermsRequired"));
      return;
    }
    setError(null);
    setPending(true);
    try {
      await staffSetupRequest(token, password, acceptTerms);
      void navigate("/login?setup=done", { replace: true });
    } catch (err) {
      setError(err instanceof Error ? err.message : t("staffSetup.page.failed"));
      setPending(false);
    }
  };

  if (token === "") {
    return (
      <section className="cq-page mx-auto max-w-md">
        <header className="cq-page-header">
          <p className="cq-brand-mark">{t("app.name")}</p>
          <h1 className="cq-page-title">{t("staffSetup.page.title")}</h1>
        </header>
        <p className="cq-alert" role="alert">
          {t("staffSetup.page.missingToken")}
        </p>
      </section>
    );
  }

  return (
    <section className="cq-page mx-auto max-w-md">
      <header className="cq-page-header">
        <p className="cq-brand-mark">{t("app.name")}</p>
        <h1 className="cq-page-title">{t("staffSetup.page.title")}</h1>
        <p className="cq-page-subtitle">{t("staffSetup.page.subtitle")}</p>
      </header>

      <form onSubmit={(e) => void onSubmit(e)} className="cq-section gap-4">
        <label className="cq-label">
          <span>{t("staffSetup.page.password")}</span>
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
        <label className="cq-label">
          <span>{t("staffSetup.page.confirm")}</span>
          <input
            type="password"
            autoComplete="new-password"
            value={confirm}
            onChange={(e) => { setConfirm(e.target.value); }}
            className="cq-field"
            minLength={8}
            required
          />
        </label>

        <TermsAcceptField id="setup-accept-terms" checked={acceptTerms} onChange={setAcceptTerms} />

        {error ? (
          <p className="cq-alert" role="alert">
            {error}
          </p>
        ) : null}

        <Button type="submit" disabled={pending || !acceptTerms} className="w-full">
          {pending ? t("staffSetup.page.submitting") : t("staffSetup.page.submit")}
        </Button>
      </form>

      <p className="mt-4 text-sm text-muted-foreground">
        <Link to="/login" className="text-primary underline-offset-2 hover:underline">
          {t("auth.loginLink")}
        </Link>
      </p>
    </section>
  );
}
