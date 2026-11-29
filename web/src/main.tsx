import * as Sentry from "@sentry/react";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";

import App from "./App.tsx";
import "./i18n";
import "./index.css";
import i18n, { applyDocumentDirection } from "./i18n";
import { initSentry, sentryEnabled } from "./lib/sentry";

applyDocumentDirection("ar");
initSentry();

const rootElement = document.getElementById("root");
if (!rootElement) {
  throw new Error("Root element #root not found");
}

// The app has no error boundary of its own, so Sentry's is used — only when enabled,
// leaving behaviour unchanged for builds without a DSN.
const app = sentryEnabled ? (
  <Sentry.ErrorBoundary fallback={<p role="alert">{i18n.t("status.unexpectedError")}</p>}>
    <App />
  </Sentry.ErrorBoundary>
) : (
  <App />
);

createRoot(rootElement).render(<StrictMode>{app}</StrictMode>);
