import { useState, type SyntheticEvent } from "react";
import { Link, useNavigate } from "react-router";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import { TermsAcceptField } from "@/features/legal/TermsAcceptField";

import { createClinicRequest } from "./api";
import { useAuth } from "./AuthProvider";

/** Anonymous clinic sign-up: creates the clinic + owner account, then drops the owner into the setup wizard. */
export function ClinicSignUpPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { login } = useAuth();

  const [name, setName] = useState("");
  const [specialty, setSpecialty] = useState("");
  const [contact, setContact] = useState("");
  const [adminEmail, setAdminEmail] = useState("");
  const [adminPassword, setAdminPassword] = useState("");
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
      const created = await createClinicRequest({
        name: name.trim(),
        specialty: specialty.trim(),
        contact: contact.trim() || null,
        adminEmail: adminEmail.trim(),
        adminPassword,
        acceptTerms,
      });
      await login(adminEmail.trim(), adminPassword, created.clinicId);
      void navigate("/owner/onboarding", { replace: true });
    } catch (err) {
      setError(err instanceof Error ? err.message : t("clinicSignup.failed"));
    } finally {
      setPending(false);
    }
  };

  return (
    <section className="cq-page mx-auto max-w-md">
      <header className="cq-page-header">
        <p className="cq-brand-mark">{t("app.name")}</p>
        <h1 className="cq-page-title">{t("clinicSignup.title")}</h1>
        <p className="cq-page-subtitle">{t("clinicSignup.subtitle")}</p>
      </header>

      <form onSubmit={(e) => void onSubmit(e)} className="cq-section gap-4">
        <label className="cq-label">
          <span>{t("clinicSignup.name")}</span>
          <input
            type="text"
            value={name}
            onChange={(e) => { setName(e.target.value); }}
            className="cq-field"
            maxLength={200}
            required
          />
        </label>
        <label className="cq-label">
          <span>{t("clinicSignup.specialty")}</span>
          <input
            type="text"
            value={specialty}
            onChange={(e) => { setSpecialty(e.target.value); }}
            className="cq-field"
            maxLength={200}
            required
          />
        </label>
        <label className="cq-label">
          <span>{t("clinicSignup.contact")}</span>
          <input
            type="text"
            autoComplete="tel"
            value={contact}
            onChange={(e) => { setContact(e.target.value); }}
            className="cq-field"
          />
        </label>
        <label className="cq-label">
          <span>{t("clinicSignup.adminEmail")}</span>
          <input
            type="text"
            autoComplete="username"
            value={adminEmail}
            onChange={(e) => { setAdminEmail(e.target.value); }}
            className="cq-field"
            required
          />
        </label>
        <label className="cq-label">
          <span>{t("auth.password")}</span>
          <input
            type="password"
            autoComplete="new-password"
            value={adminPassword}
            onChange={(e) => { setAdminPassword(e.target.value); }}
            className="cq-field"
            minLength={8}
            required
          />
        </label>
        <p className="text-xs text-muted-foreground">{t("auth.passwordHint")}</p>

        <TermsAcceptField
          id="clinic-accept-terms"
          checked={acceptTerms}
          onChange={setAcceptTerms}
        />

        {error ? (
          <p className="cq-alert" role="alert">
            {error}
          </p>
        ) : null}

        <Button type="submit" disabled={pending || !acceptTerms} className="w-full">
          {pending ? t("clinicSignup.creating") : t("clinicSignup.submit")}
        </Button>
      </form>

      <p className="mt-4 text-sm text-muted-foreground">
        {t("auth.hasAccount")}{" "}
        <Link to="/login" className="text-primary underline-offset-2 hover:underline">
          {t("auth.loginLink")}
        </Link>
      </p>
    </section>
  );
}
