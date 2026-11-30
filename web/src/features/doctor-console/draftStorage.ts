// Unsaved consultation drafts contain PHI (clinical notes, prescriptions). They live in
// sessionStorage (survives a refresh, gone when the tab closes) under a key scoped to the
// signed-in user, and are purged on sign-out and clinic switch.

const PREFIX = "cqc:consult:";

function draftKey(userId: string, appointmentId: string): string {
  return `${PREFIX}${userId}:${appointmentId}`;
}

// eslint-disable-next-line @typescript-eslint/no-unnecessary-type-parameters -- caller picks the stored shape
export function loadDraft<T = unknown>(
  userId: string | null | undefined,
  appointmentId: string,
): T | null {
  if (!userId) return null;
  try {
    const raw = sessionStorage.getItem(draftKey(userId, appointmentId));
    return raw ? (JSON.parse(raw) as T) : null;
  } catch {
    return null;
  }
}

export function saveDraft(
  userId: string | null | undefined,
  appointmentId: string,
  draft: unknown,
): void {
  if (!userId) return;
  try {
    sessionStorage.setItem(draftKey(userId, appointmentId), JSON.stringify(draft));
  } catch {
    /* storage full or unavailable — the in-memory draft still holds */
  }
}

export function removeDraft(
  userId: string | null | undefined,
  appointmentId: string,
): void {
  if (!userId) return;
  try {
    sessionStorage.removeItem(draftKey(userId, appointmentId));
  } catch {
    /* ignore */
  }
}

function purgeStore(getStore: () => Storage): void {
  try {
    const store = getStore();
    const keys: string[] = [];
    for (let i = 0; i < store.length; i += 1) {
      const key = store.key(i);
      if (key?.startsWith(PREFIX)) keys.push(key);
    }
    for (const key of keys) store.removeItem(key);
  } catch {
    /* storage unavailable */
  }
}

/** Removes legacy drafts that older builds left in localStorage. */
export function purgeLegacyLocalDrafts(): void {
  purgeStore(() => localStorage);
}

/** Removes every consultation draft from sessionStorage and (legacy) localStorage. */
export function clearAllConsultDrafts(): void {
  purgeStore(() => sessionStorage);
  purgeLegacyLocalDrafts();
}
