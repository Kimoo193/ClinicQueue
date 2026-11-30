import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";

import { getClinicQr } from "./api";

/** Public registration URL for a clinic slug (`/r/<slug>` on the current origin). */
// eslint-disable-next-line react-refresh/only-export-components -- small pure helper colocated with its component
export function clinicJoinUrl(slug: string): string {
  const path = `/r/${slug}`;
  return typeof window !== "undefined" ? `${window.location.origin}${path}` : path;
}

/**
 * The clinic's patient join link + QR entry, shared by owner settings and the onboarding wizard's
 * final step. Uses the owner-only `qr-code` endpoint (`getClinicQr`) for the slug and stored QR URL.
 */
export function ClinicShareCard({
  clinicId,
  fallbackSlug,
}: {
  clinicId: string;
  /** Slug known from the settings payload, used if the QR endpoint has not answered. */
  fallbackSlug?: string;
}) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);

  const qrQuery = useQuery({
    queryKey: ["owner-qr", clinicId],
    queryFn: () => getClinicQr(clinicId),
  });

  const slug = qrQuery.data?.subdomainSlug || fallbackSlug || "";
  const joinUrl = slug ? clinicJoinUrl(slug) : null;
  const canShare = typeof navigator !== "undefined" && typeof navigator.share === "function";

  const copy = async () => {
    if (!joinUrl) return;
    try {
      await navigator.clipboard.writeText(joinUrl);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  };

  const share = async () => {
    if (!joinUrl) return;
    try {
      await navigator.share({ url: joinUrl });
    } catch {
      // The user dismissed the share sheet — nothing to do.
    }
  };

  if (qrQuery.isLoading) {
    return <p className="cq-status">{t("ownerSettings.loading")}</p>;
  }

  if (!joinUrl) {
    return <p className="cq-empty-friendly">{t("ownerSettings.qrUnavailable")}</p>;
  }

  return (
    <div className="flex flex-col gap-3">
      <p className="cq-field-mono text-sm break-all" dir="ltr" data-testid="clinic-join-url">
        {joinUrl}
      </p>
      <div className="flex flex-wrap gap-2 print:hidden">
        <Button type="button" variant="outline" onClick={() => void copy()}>
          {copied ? t("ownerSettings.linkCopied") : t("ownerSettings.copyLink")}
        </Button>
        {canShare ? (
          <Button type="button" variant="outline" onClick={() => void share()}>
            {t("ownerSettings.shareLink")}
          </Button>
        ) : null}
        <Button type="button" variant="outline" onClick={() => { window.print(); }}>
          {t("ownerSettings.printLink")}
        </Button>
      </div>
      <span className="sr-only" role="status">
        {copied ? t("ownerSettings.linkCopied") : ""}
      </span>
      {qrQuery.data?.qrCodeUrl ? (
        <a
          href={qrQuery.data.qrCodeUrl}
          target="_blank"
          rel="noreferrer"
          className="text-sm text-primary underline"
        >
          {t("ownerSettings.openQr")}
        </a>
      ) : (
        <p className="text-sm text-muted-foreground">{t("ownerSettings.qrLinkOnly")}</p>
      )}
    </div>
  );
}
