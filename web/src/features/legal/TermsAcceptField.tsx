import { Link } from "react-router";
import { useTranslation } from "react-i18next";

/** "I agree to the Terms and Privacy Policy" checkbox shared by every sign-up / acceptance surface. */
export function TermsAcceptField({
  id,
  checked,
  onChange,
}: {
  id: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
}) {
  const { t } = useTranslation();
  return (
    <div className="cq-check items-start">
      <input
        id={id}
        type="checkbox"
        checked={checked}
        onChange={(e) => { onChange(e.target.checked); }}
        aria-required="true"
        className="mt-0.5"
      />
      <label htmlFor={id}>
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
  );
}
