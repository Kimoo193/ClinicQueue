import { useState } from "react";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import type { StaffInvitationIssued } from "@/features/owner-onboarding/api";

import { absoluteInviteLink, whatsappShareUrl } from "./invitationLinks";

/**
 * One-time invitation code shown to the owner right after creating (or re-issuing) an invitation.
 * The raw code lives only in component state — the API cannot show it again.
 */
export function InvitationCodeCard({
  invitation,
  onDismiss,
}: {
  invitation: StaffInvitationIssued;
  onDismiss: () => void;
}) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState<"ok" | "failed" | null>(null);
  const inviteUrl = absoluteInviteLink(window.location.origin, invitation.link);
  const message = t("staffInvite.shareMessage", { url: inviteUrl });
  const title = invitation.displayName
    ? t("staffInvite.cardTitleNamed", { name: invitation.displayName })
    : t("staffInvite.cardTitle");

  const copy = async (text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      setCopied("ok");
    } catch {
      setCopied("failed");
    }
  };

  return (
    <section
      className="flex flex-col gap-3 rounded-xl border border-border bg-surface p-4"
      aria-labelledby="invitation-code-title"
    >
      <h4 id="invitation-code-title" className="font-medium">
        {title}
      </h4>
      <p className="text-sm text-muted-foreground">{t("staffInvite.cardNote")}</p>

      <label className="cq-label">
        <span>{t("staffInvite.linkLabel")}</span>
        <input type="text" readOnly dir="ltr" value={inviteUrl} className="cq-field" />
      </label>
      <label className="cq-label">
        <span>{t("staffInvite.codeLabel")}</span>
        <input type="text" readOnly dir="ltr" value={invitation.code} className="cq-field" />
      </label>

      <div className="flex flex-wrap items-center gap-2">
        <Button type="button" variant="outline" size="sm" onClick={() => void copy(inviteUrl)}>
          {t("staffInvite.copyLink")}
        </Button>
        <Button type="button" variant="outline" size="sm" onClick={() => void copy(invitation.code)}>
          {t("staffInvite.copyCode")}
        </Button>
        <a
          href={whatsappShareUrl(message)}
          target="_blank"
          rel="noopener noreferrer"
          className="text-sm text-primary underline-offset-2 hover:underline"
        >
          {t("staffInvite.whatsapp")}
        </a>
        <Button type="button" variant="ghost" size="sm" className="ms-auto" onClick={onDismiss}>
          {t("staffInvite.dismiss")}
        </Button>
      </div>

      <p role="status" className="text-sm text-muted-foreground">
        {copied === "ok" ? t("staffInvite.copied") : ""}
      </p>
      {copied === "failed" ? (
        <p className="cq-alert" role="alert">
          {t("staffInvite.copyFailed")}
        </p>
      ) : null}
    </section>
  );
}
