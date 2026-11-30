/** Absolute URL an invited staff member opens, from the API's relative `/setup?token=...` path. */
export function absoluteSetupLink(origin: string, setupLink: string): string {
  return `${origin.replace(/\/+$/, "")}${setupLink}`;
}

/** WhatsApp "share with a contact of your choice" link — no phone number needed. */
export function whatsappShareUrl(message: string): string {
  return `https://wa.me/?text=${encodeURIComponent(message)}`;
}
