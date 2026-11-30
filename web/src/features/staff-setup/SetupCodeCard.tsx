import { useState } from "react";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import type { StaffSetupCode } from "@/features/owner-onboarding/api";

import { absoluteSetupLink, whatsappShareUrl } from "./setupCode";

/**
 * One-time setup code shown to the owner right after inviting staff (or regenerating a code).
 * The raw code lives only in component state — the API cannot show it again.
 */
export function SetupCodeCard({
  staffLabel,
  code,
  onDismiss,
}: {
  staffLabel: string;
  code: StaffSetupCode;
  onDismiss: () => void;
}) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState<"setupUrl" | "code" | "failed" | null>(null);
  const setupUrl = absoluteSetupLink(window.location.origin, code.setupLink);
  const message = t("staffSetup.shareMessage", { url: setupUrl });

  const copy = async (kind: "setupUrl" | "code") => {
    try {
      await navigator.clipboard.writeText(kind === "setupUrl" ? setupUrl : code.setupToken);
      setCopied(kind);
    } catch {
      setCopied("failed");
    }
  };

  return (
    <section
      className="flex flex-col gap-3 rounded-xl border border-border bg-surface p-4"
      aria-labelledby="setup-code-title"
    >
      <h4 id="setup-code-title" className="font-medium">
        {t("staffSetup.cardTitle", { name: staffLabel })}
      </h4>
      <p className="text-sm text-muted-foreground">{t("staffSetup.cardNote")}</p>

      <label className="cq-label">
        <span>{t("staffSetup.linkLabel")}</span>
        <input type="text" readOnly dir="ltr" value={setupUrl} className="cq-field" />
      </label>
      <label className="cq-label">
        <span>{t("staffSetup.codeLabel")}</span>
        <input type="text" readOnly dir="ltr" value={code.setupToken} className="cq-field" />
      </label>

      <div className="flex flex-wrap items-center gap-2">
        <Button type="button" variant="outline" size="sm" onClick={() => void copy("setupUrl")}>
          {t("staffSetup.copyLink")}
        </Button>
        <Button type="button" variant="outline" size="sm" onClick={() => void copy("code")}>
          {t("staffSetup.copyCode")}
        </Button>
        <a
          href={whatsappShareUrl(message)}
          target="_blank"
          rel="noopener noreferrer"
          className="text-sm text-primary underline-offset-2 hover:underline"
        >
          {t("staffSetup.whatsapp")}
        </a>
        <Button type="button" variant="ghost" size="sm" className="ms-auto" onClick={onDismiss}>
          {t("staffSetup.dismiss")}
        </Button>
      </div>

      <p role="status" className="text-sm text-muted-foreground">
        {copied === "setupUrl" || copied === "code" ? t("staffSetup.copied") : ""}
      </p>
      {copied === "failed" ? (
        <p className="cq-alert" role="alert">
          {t("staffSetup.copyFailed")}
        </p>
      ) : null}
    </section>
  );
}
