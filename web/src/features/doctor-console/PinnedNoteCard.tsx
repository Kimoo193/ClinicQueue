import { useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { updatePinnedNote } from "./api";

type Props = {
  appointmentId: string;
  pinnedNote: string | null;
  readOnly: boolean;
};

/**
 * Doctor's private pinned note about the patient (FR-131): collapsed by default, but the first
 * line always shows so it surfaces every time the file opens. Never rendered for patients — the
 * server excludes it from every patient-facing response (FR-126/128).
 */
export function PinnedNoteCard({ appointmentId, pinnedNote, readOnly }: Props) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [expanded, setExpanded] = useState(false);
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState(pinnedNote ?? "");
  const [error, setError] = useState<string | null>(null);

  const saveMutation = useMutation({
    mutationFn: (value: string) => updatePinnedNote(appointmentId, value),
    onSuccess: async (saved) => {
      setError(null);
      setEditing(false);
      setText(saved ?? "");
      await queryClient.invalidateQueries({
        queryKey: ["consultation", appointmentId],
      });
    },
    onError: (e: Error) => {
      setError(e.message);
    },
  });

  const note = pinnedNote?.trim() ?? "";

  if (!note && !editing) {
    if (readOnly) return null;
    return (
      <button
        type="button"
        onClick={() => {
          setEditing(true);
          setExpanded(true);
        }}
        className="inline-flex h-10 items-center gap-2 self-start rounded-[10px] border border-dashed border-border px-4 text-sm font-bold text-muted-foreground"
      >
        <span aria-hidden>📌</span>
        {t("doctor.consultation.pinnedAdd")}
      </button>
    );
  }

  return (
    <section
      aria-label={t("doctor.consultation.pinnedTitle")}
      className="flex flex-col gap-2 rounded-2xl border border-[#ecd28b] bg-[#fdf7e6] p-4"
    >
      <div className="flex items-center justify-between gap-3">
        <div className="flex items-center gap-2">
          <span aria-hidden>📌</span>
          <span className="text-sm font-extrabold text-[#7a5a00]">
            {t("doctor.consultation.pinnedTitle")}
          </span>
          <span className="text-xs font-semibold text-[#8c7a45]">
            {t("doctor.consultation.pinnedPrivate")}
          </span>
        </div>
        {!editing && note ? (
          <button
            type="button"
            onClick={() => {
              setExpanded((v) => !v);
            }}
            aria-expanded={expanded}
            className="text-sm font-bold text-[#7a5a00] underline-offset-2 hover:underline"
          >
            {expanded
              ? t("doctor.consultation.pinnedHide")
              : t("doctor.consultation.pinnedShow")}
          </button>
        ) : null}
      </div>

      {editing ? (
        <form
          className="flex flex-col gap-2"
          onSubmit={(e) => {
            e.preventDefault();
            saveMutation.mutate(text);
          }}
        >
          <textarea
            value={text}
            onChange={(e) => {
              setText(e.target.value);
            }}
            maxLength={2000}
            rows={3}
            autoFocus
            placeholder={t("doctor.consultation.pinnedPlaceholder")}
            aria-label={t("doctor.consultation.pinnedTitle")}
            className="w-full resize-y rounded-[10px] border border-[#ecd28b] bg-white p-3 text-base text-foreground"
          />
          {error ? (
            <p className="cq-alert" role="alert">
              {error}
            </p>
          ) : null}
          <div className="flex gap-2">
            <button
              type="submit"
              disabled={saveMutation.isPending}
              className="inline-flex h-10 items-center rounded-[10px] bg-[#7a5a00] px-4 text-sm font-bold text-white disabled:opacity-60"
            >
              {t("doctor.consultation.pinnedSave")}
            </button>
            <button
              type="button"
              onClick={() => {
                setEditing(false);
                setText(pinnedNote ?? "");
                setError(null);
              }}
              className="inline-flex h-10 items-center rounded-[10px] border border-[#ecd28b] px-4 text-sm font-bold text-[#7a5a00]"
            >
              {t("doctor.consultation.pinnedCancel")}
            </button>
          </div>
        </form>
      ) : (
        <>
          <p
            className={
              expanded
                ? "whitespace-pre-wrap text-base font-medium text-foreground"
                : "truncate text-base font-medium text-foreground"
            }
          >
            {note}
          </p>
          {expanded && !readOnly ? (
            <button
              type="button"
              onClick={() => {
                setText(note);
                setEditing(true);
              }}
              className="self-start text-sm font-bold text-[#7a5a00] underline-offset-2 hover:underline"
            >
              {t("doctor.consultation.pinnedEdit")}
            </button>
          ) : null}
        </>
      )}
    </section>
  );
}
