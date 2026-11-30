/** Absolute URL the invited person opens, from the API's relative `/join-staff?code=...` path. */
export function absoluteInviteLink(origin: string, link: string): string {
  return `${origin.replace(/\/+$/, "")}${link}`;
}

/** WhatsApp "share with a contact of your choice" link — no phone number needed. */
export function whatsappShareUrl(message: string): string {
  return `https://wa.me/?text=${encodeURIComponent(message)}`;
}

/** In-app path to come back to after signing in, carrying the invitation code. */
export function joinStaffReturnTo(code: string): string {
  return `/join-staff?code=${encodeURIComponent(code)}`;
}

/** Login URL that returns to the join page once the user has signed in. */
export function loginThenJoinUrl(code: string): string {
  return `/login?returnTo=${encodeURIComponent(joinStaffReturnTo(code))}`;
}
