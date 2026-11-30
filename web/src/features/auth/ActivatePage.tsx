import { useState, type SyntheticEvent } from "react";
import { Link, useNavigate, useSearchParams } from "react-router";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";

import {
  PhoneVerificationError,
  completePhoneVerification,
  requestPhoneVerification,
} from "./api";
import { useAuth } from "./AuthProvider";
import { TermsAcceptField } from "@/features/legal/TermsAcceptField";

type Step = "phone" | "code";

/** Self-activation of a clinic-created account: phone -> SMS code + password + terms. */
export function ActivatePage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const { login } = useAuth();

  const [step, setStep] = useState<Step>("phone");
  const [phone, setPhone] = useState(searchParams.get("phone") ?? "");
  const [code, setCode] = useState("");
  const [password, setPassword] = useState("");
  const [acceptTerms, setAcceptTerms] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);

  const describe = (err: unknown, fallbackKey: string): string => {
    if (err instanceof PhoneVerificationError) {
      if (err.failure === "unavailable") {
        return t("activate.unavailable");
      }
      if (err.failure === "invalid") {
        return t("activate.invalidCode");
      }
    }
    return t(fallbackKey);
  };

  const sendCode = async () => {
    setError(null);
    setPending(true);
    try {
      await requestPhoneVerification(phone.trim());
      setStep("code");
    } catch (err) {
      setError(describe(err, "activate.requestFailed"));
    } finally {
      setPending(false);
    }
  };

  const onPhoneSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    void sendCode();
  };

  const onCompleteSubmit = async (event: SyntheticEvent) => {
    event.preventDefault();
    if (!acceptTerms) {
      setError(t("auth.acceptTermsRequired"));
      return;
    }
    setError(null);
    setPending(true);
    try {
      await completePhoneVerification(phone.trim(), code.trim(), password, acceptTerms);
    } catch (err) {
      setError(describe(err, "activate.completeFailed"));
      setPending(false);
      return;
    }

    try {
      const result = await login(phone.trim(), password);
      if (result.kind === "choose-clinic") {
        void navigate("/choose-clinic", { replace: true });
      } else if (result.kind === "find-clinic") {
        void navigate("/find-clinic", { replace: true });
      } else {
        void navigate(result.homePath, { replace: true });
      }
    } catch {
      // Account is active; only the automatic sign-in failed.
      void navigate("/login", { replace: true });
    } finally {
      setPending(false);
    }
  };

  return (
    <section className="cq-page mx-auto max-w-md">
      <header className="cq-page-header">
        <p className="cq-brand-mark">{t("app.name")}</p>
        <h1 className="cq-page-title">{t("activate.title")}</h1>
        <p className="cq-page-subtitle">{t("activate.subtitle")}</p>
      </header>

      {step === "phone" ? (
        <form onSubmit={onPhoneSubmit} className="cq-section gap-4">
          <label className="cq-label">
            <span>{t("activate.phoneLabel")}</span>
            <input
              type="tel"
              autoComplete="tel"
              inputMode="tel"
              dir="ltr"
              value={phone}
              onChange={(e) => { setPhone(e.target.value); }}
              className="cq-field"
              required
            />
          </label>

          {error ? (
            <p className="cq-alert" role="alert">
              {error}
            </p>
          ) : null}

          <Button type="submit" disabled={pending || phone.trim() === ""} className="w-full">
            {pending ? t("activate.sending") : t("activate.sendCode")}
          </Button>
        </form>
      ) : (
        <form onSubmit={(e) => void onCompleteSubmit(e)} className="cq-section gap-4">
          <p className="text-sm text-muted-foreground" role="status">
            {t("activate.codeSentNotice")}
          </p>
          <label className="cq-label">
            <span>{t("activate.codeLabel")}</span>
            <input
              type="text"
              autoComplete="one-time-code"
              inputMode="numeric"
              pattern="[0-9]{6}"
              maxLength={6}
              dir="ltr"
              value={code}
              onChange={(e) => { setCode(e.target.value); }}
              className="cq-field"
              required
            />
          </label>
          <label className="cq-label">
            <span>{t("activate.passwordLabel")}</span>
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

          <TermsAcceptField id="activate-accept-terms" checked={acceptTerms} onChange={setAcceptTerms} />

          {error ? (
            <p className="cq-alert" role="alert">
              {error}
            </p>
          ) : null}

          <Button type="submit" disabled={pending || !acceptTerms} className="w-full">
            {pending ? t("activate.submitting") : t("activate.submit")}
          </Button>

          <div className="flex flex-wrap gap-4 text-sm">
            <button
              type="button"
              disabled={pending}
              onClick={() => void sendCode()}
              className="text-primary underline-offset-2 hover:underline"
            >
              {t("activate.resend")}
            </button>
            <button
              type="button"
              disabled={pending}
              onClick={() => {
                setStep("phone");
                setError(null);
                setCode("");
              }}
              className="text-primary underline-offset-2 hover:underline"
            >
              {t("activate.changePhone")}
            </button>
          </div>
        </form>
      )}

      <p className="mt-4 text-sm text-muted-foreground">
        {t("activate.hasAccount")}{" "}
        <Link to="/login" className="text-primary underline-offset-2 hover:underline">
          {t("auth.loginLink")}
        </Link>
      </p>
    </section>
  );
}
