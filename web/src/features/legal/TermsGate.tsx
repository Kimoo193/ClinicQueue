import { useState, type ReactNode, type SyntheticEvent } from "react";
import { useLocation } from "react-router";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import { useAuth } from "@/features/auth/AuthProvider";

import { TermsAcceptField } from "./TermsAcceptField";

/** Paths that must stay reachable while the gate is up (reading the documents being accepted). */
const EXEMPT_PATHS = ["/terms", "/privacy", "/login", "/join-staff"];

// eslint-disable-next-line react-refresh/only-export-components -- small pure helper colocated with its component
export function isTermsGateExempt(pathname: string): boolean {
  return EXEMPT_PATHS.includes(pathname);
}

/**
 * Blocks the app behind an "accept the updated terms" screen when the API reports
 * `termsAcceptanceRequired` — staff accounts provisioned by an owner, and everyone after a
 * `LegalDocuments.CurrentVersion` bump.
 */
export function TermsGate({ children }: { children: ReactNode }) {
  const { user } = useAuth();
  const { pathname } = useLocation();

  if (user?.termsAcceptanceRequired && !isTermsGateExempt(pathname)) {
    return <AcceptTermsScreen />;
  }
  return children;
}

function AcceptTermsScreen() {
  const { t } = useTranslation();
  const { acceptTerms, logout } = useAuth();
  const [checked, setChecked] = useState(false);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const onSubmit = async (event: SyntheticEvent) => {
    event.preventDefault();
    if (!checked) {
      setError(t("auth.acceptTermsRequired"));
      return;
    }
    setError(null);
    setPending(true);
    try {
      await acceptTerms();
    } catch (err) {
      setError(err instanceof Error ? err.message : t("terms.gateFailed"));
    } finally {
      setPending(false);
    }
  };

  return (
    <main id="main-content" className="cq-app-shell">
      <section className="cq-page mx-auto max-w-md" aria-labelledby="terms-gate-title">
        <header className="cq-page-header">
          <p className="cq-brand-mark">{t("app.name")}</p>
          <h1 id="terms-gate-title" className="cq-page-title">
            {t("terms.gateTitle")}
          </h1>
          <p className="cq-page-subtitle">{t("terms.gateSubtitle")}</p>
        </header>

        <form onSubmit={(e) => void onSubmit(e)} className="cq-section gap-4">
          <TermsAcceptField id="gate-accept-terms" checked={checked} onChange={setChecked} />

          {error ? (
            <p className="cq-alert" role="alert">
              {error}
            </p>
          ) : null}

          <Button type="submit" disabled={pending || !checked} className="w-full">
            {pending ? t("terms.gateAccepting") : t("terms.gateAccept")}
          </Button>
          <Button type="button" variant="outline" onClick={() => void logout()} className="w-full">
            {t("terms.gateLogout")}
          </Button>
        </form>
      </section>
    </main>
  );
}
