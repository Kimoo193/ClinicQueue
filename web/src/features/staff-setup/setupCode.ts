/** Absolute URL an invited staff member opens, from the API's relative `/setup?token=...` path. */
export function absoluteSetupLink(origin: string, setupLink: string): string {
  return `${origin.replace(/\/+$/, "")}${setupLink}`;
}

/** WhatsApp "share with a contact of your choice" link — no phone number needed. */
export function whatsappShareUrl(message: string): string {
  return `https://wa.me/?text=${encodeURIComponent(message)}`;
}

/** i18n key for the note shown after an invite that did not produce a code, or null when a code was issued. */
export function inviteNoticeKey(invite: {
  setupRequired: boolean;
  setupPendingElsewhere: boolean;
}): "staffSetup.existingAccount" | "staffSetup.pendingElsewhere" | null {
  if (invite.setupPendingElsewhere) return "staffSetup.pendingElsewhere";
  return invite.setupRequired ? null : "staffSetup.existingAccount";
}
