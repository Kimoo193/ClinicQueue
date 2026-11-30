import { Link } from "react-router";
import { useTranslation } from "react-i18next";

import { TERMS_VERSION } from "./legalVersion";

type LegalSection = { heading: string; body: string[] };

type LegalDocument = "privacy" | "terms";

function isSection(value: unknown): value is LegalSection {
  if (typeof value !== "object" || value === null) {
    return false;
  }
  const candidate = value as Record<string, unknown>;
  return (
    typeof candidate.heading === "string" &&
    Array.isArray(candidate.body) &&
    candidate.body.every((line) => typeof line === "string")
  );
}

/** Public, plain-language draft of a legal document; copy lives in the i18n catalogs. */
export function LegalPage({ document }: { document: LegalDocument }) {
  const { t } = useTranslation();

  const rawSections: unknown = t(`legal.${document}.sections`, {
    returnObjects: true,
  });
  const sections = Array.isArray(rawSections) ? rawSections.filter(isSection) : [];

  return (
    <article className="cq-page mx-auto max-w-2xl">
      <p className="cq-banner-warning" role="note">
        <strong>{t("legal.draftNotice")}</strong>
        <span className="block">{t("legal.draftNoticeDetail")}</span>
      </p>

      <header className="cq-page-header">
        <h1 className="cq-page-title">{t(`legal.${document}.title`)}</h1>
        <p className="cq-page-subtitle">{t(`legal.${document}.intro`)}</p>
        <p className="text-xs text-muted-foreground">
          {t("legal.version", { version: TERMS_VERSION })}
        </p>
      </header>

      {sections.map((section) => (
        <section key={section.heading} className="cq-section gap-2">
          <h2 className="cq-section-title">{section.heading}</h2>
          {section.body.map((line) => (
            <p key={line} className="text-sm">
              {line}
            </p>
          ))}
        </section>
      ))}

      <p className="mt-4 text-sm">
        <Link to="/" className="text-primary underline-offset-2 hover:underline">
          {t("legal.backHome")}
        </Link>
      </p>
    </article>
  );
}
