import { useQuery } from "@tanstack/react-query";
import { useState, type SyntheticEvent } from "react";
import { Link, useNavigate, useSearchParams } from "react-router";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import {
  StaffInvitationError,
  previewStaffInvitation,
  redeemNewStaffInvitation,
  redeemStaffInvitation,
} from "@/features/auth/api";
import { useAuth } from "@/features/auth/AuthProvider";
import { TermsAcceptField } from "@/features/legal/TermsAcceptField";

import { loginThenJoinUrl } from "./invitationLinks";

/**
 * Public page opened from an owner's invitation link. Signed in: attach the staff membership to this account.
 * Not signed in: create a staff account (or sign in first and come back here).
 */
export function JoinStaffPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const { user, login, switchClinic } = useAuth();
  const code = searchParams.get("code")?.trim() ?? "";

  const [emailOrPhone, setEmailOrPhone] = useState("");
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [acceptTerms, setAcceptTerms] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);

  const preview = useQuery({
    queryKey: ["staff-invite-preview", code],
    queryFn: () => previewStaffInvitation(code),
    enabled: code !== "",
    retry: false,
  });

  const describe = (err: unknown): string => {
    if (err instanceof StaffInvitationError) {
      if (err.failure === "invalid") return t("staffInvite.join.invalid");
      if (err.failure === "identifier_exists") return t("staffInvite.join.identifierExists");
      if (err.failure === "already_member") return t("staffInvite.join.alreadyMember");
    }
    return t("staffInvite.join.failed");
  };

  const onJoinSignedIn = async () => {
    setError(null);
    setPending(true);
    try {
      const result = await redeemStaffInvitation(code);
      const home = await switchClinic(result.clinicId);
      void navigate(home, { replace: true });
    } catch (err) {
      setError(describe(err));
      setPending(false);
    }
  };

  const onCreateAccount = async (event: SyntheticEvent) => {
    event.preventDefault();
    if (password !== confirm) {
      setError(t("staffInvite.join.mismatch"));
      return;
    }
    if (!acceptTerms) {
      setError(t("auth.acceptTermsRequired"));
      return;
    }
    setError(null);
    setPending(true);
    try {
      const result = await redeemNewStaffInvitation(code, emailOrPhone.trim(), password, acceptTerms);
      const signedIn = await login(emailOrPhone.trim(), password, result.clinicId);
      void navigate(signedIn.kind === "ready" ? signedIn.homePath : "/login", { replace: true });
    } catch (err) {
      setError(describe(err));
      setPending(false);
    }
  };

  const header = (
    <header className="cq-page-header">
      <p className="cq-brand-mark">{t("app.name")}</p>
      <h1 className="cq-page-title">{t("staffInvite.join.title")}</h1>
    </header>
  );

  if (code === "" || preview.isError || (preview.isSuccess && preview.data === null)) {
    return (
      <section className="cq-page mx-auto max-w-md">
        {header}
        <p className="cq-alert" role="alert">
          {t("staffInvite.join.invalid")}
        </p>
      </section>
    );
  }

  if (!preview.data) {
    return (
      <section className="cq-page mx-auto max-w-md">
        {header}
        <p className="cq-status" role="status">
          {t("staffInvite.join.loading")}
        </p>
      </section>
    );
  }

  const summary = t("staffInvite.join.summary", {
    clinic: preview.data.clinicName,
    role: t(`staffInvite.role.${preview.data.role}`, { defaultValue: preview.data.role }),
  });

  return (
    <section className="cq-page mx-auto max-w-md">
      {header}
      <p className="cq-page-subtitle">{summary}</p>

      {user ? (
        <div className="cq-section gap-4">
          {error ? (
            <p className="cq-alert" role="alert">
              {error}
            </p>
          ) : null}
          <Button type="button" disabled={pending} className="w-full" onClick={() => void onJoinSignedIn()}>
            {pending ? t("staffInvite.join.joining") : t("staffInvite.join.joinButton", {
              clinic: preview.data.clinicName,
              role: t(`staffInvite.role.${preview.data.role}`, { defaultValue: preview.data.role }),
            })}
          </Button>
        </div>
      ) : (
        <>
          <form onSubmit={(e) => void onCreateAccount(e)} className="cq-section gap-4">
            <label className="cq-label">
              <span>{t("staffInvite.join.emailOrPhone")}</span>
              <input
                type="text"
                autoComplete="username"
                dir="ltr"
                value={emailOrPhone}
                onChange={(e) => { setEmailOrPhone(e.target.value); }}
                className="cq-field"
                required
              />
            </label>
            <label className="cq-label">
              <span>{t("staffInvite.join.password")}</span>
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
              <span>{t("staffInvite.join.confirm")}</span>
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

            <TermsAcceptField id="join-staff-accept-terms" checked={acceptTerms} onChange={setAcceptTerms} />

            {error ? (
              <p className="cq-alert" role="alert">
                {error}
              </p>
            ) : null}

            <Button type="submit" disabled={pending || !acceptTerms} className="w-full">
              {pending ? t("staffInvite.join.submitting") : t("staffInvite.join.submit")}
            </Button>
          </form>

          <p className="mt-4 text-sm text-muted-foreground">
            {t("staffInvite.join.haveAccount")}{" "}
            <Link to={loginThenJoinUrl(code)} className="text-primary underline-offset-2 hover:underline">
              {t("auth.loginLink")}
            </Link>
          </p>
        </>
      )}
    </section>
  );
}
