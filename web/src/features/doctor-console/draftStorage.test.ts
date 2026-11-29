import { beforeEach, describe, expect, it } from "vitest";

import {
  clearAllConsultDrafts,
  loadDraft,
  purgeLegacyLocalDrafts,
  removeDraft,
  saveDraft,
} from "./draftStorage";

const draft = { notes: "n", lines: [{ id: "1", text: "x" }] };

describe("draftStorage", () => {
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
  });

  it("round-trips a draft in sessionStorage only", () => {
    saveDraft("u1", "a1", draft);
    expect(loadDraft("u1", "a1")).toEqual(draft);
    expect(sessionStorage.getItem("cqc:consult:u1:a1")).not.toBeNull();
    expect(localStorage.length).toBe(0);
    removeDraft("u1", "a1");
    expect(loadDraft("u1", "a1")).toBeNull();
  });

  it("scopes drafts to the user", () => {
    saveDraft("u1", "a1", draft);
    expect(loadDraft("u2", "a1")).toBeNull();
    saveDraft("u2", "a1", { notes: "other", lines: [] });
    expect(loadDraft<typeof draft>("u1", "a1")?.notes).toBe("n");
  });

  it("does not persist without a user id", () => {
    saveDraft(undefined, "a1", draft);
    saveDraft(null, "a1", draft);
    expect(sessionStorage.length).toBe(0);
    expect(loadDraft(undefined, "a1")).toBeNull();
  });

  it("returns null for corrupt JSON", () => {
    sessionStorage.setItem("cqc:consult:u1:a1", "{bad");
    expect(loadDraft("u1", "a1")).toBeNull();
  });

  it("clearAllConsultDrafts purges both storages and keeps unrelated keys", () => {
    saveDraft("u1", "a1", draft);
    saveDraft("u2", "a2", draft);
    localStorage.setItem("cqc:consult:legacy-id", "{}");
    localStorage.setItem("cqc:lang", "ar");
    sessionStorage.setItem("other", "keep");

    clearAllConsultDrafts();

    expect(sessionStorage.getItem("cqc:consult:u1:a1")).toBeNull();
    expect(sessionStorage.getItem("cqc:consult:u2:a2")).toBeNull();
    expect(localStorage.getItem("cqc:consult:legacy-id")).toBeNull();
    expect(localStorage.getItem("cqc:lang")).toBe("ar");
    expect(sessionStorage.getItem("other")).toBe("keep");
  });

  it("purgeLegacyLocalDrafts leaves sessionStorage drafts alone", () => {
    saveDraft("u1", "a1", draft);
    localStorage.setItem("cqc:consult:legacy-id", "{}");
    purgeLegacyLocalDrafts();
    expect(localStorage.length).toBe(0);
    expect(loadDraft("u1", "a1")).toEqual(draft);
  });
});
