import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type SyntheticEvent } from "react";
import { useTranslation } from "react-i18next";

import { Button } from "@/components/ui/button";
import {
  createStaffInvitation,
  listStaffInvitations,
  reissueStaffInvitation,
  revokeStaffInvitation,
  type StaffInvitationIssued,
  type StaffKind,
} from "@/features/owner-onboarding/api";

import { InvitationCodeCard } from "./InvitationCodeCard";

const ROLE_BY_KIND: Record<StaffKind, "Receptionist" | "Doctor"> = {
  receptionists: "Receptionist",
  doctors: "Doctor",
};

/**
 * Owner UI to invite staff with a redeemable code: create (optional label), show the code once, list pending
 * invitations with Revoke / Re-issue. Staff are never matched by email or phone.
 */
export function StaffInvitationsPanel({ clinicId, kind }: { clinicId: string; kind: StaffKind }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [name, setName] = useState("");
  const [issued, setIssued] = useState<StaffInvitationIssued | null>(null);
  const [error, setError] = useState<string | null>(null);
  const queryKey = ["staff-invitations", clinicId];
  const role = ROLE_BY_KIND[kind];

  const list = useQuery({ queryKey, queryFn: () => listStaffInvitations(clinicId) });
  const refresh = () => queryClient.invalidateQueries({ queryKey });

  const create = useMutation({
    mutationFn: () => createStaffInvitation(clinicId, kind, name.trim() || undefined),
    onSuccess: async (result) => {
      setError(null);
      setName("");
      setIssued(result);
      await refresh();
    },
    onError: (e: Error) => { setError(e.message); },
  });

  const revoke = useMutation({
    mutationFn: (invitationId: string) => revokeStaffInvitation(clinicId, invitationId),
    onSuccess: async () => {
      setError(null);
      setIssued(null);
      await refresh();
    },
    onError: (e: Error) => { setError(e.message); },
  });

  const reissue = useMutation({
    mutationFn: (invitationId: string) => reissueStaffInvitation(clinicId, invitationId),
    onSuccess: async (result) => {
      setError(null);
      setIssued(result);
      await refresh();
    },
    onError: (e: Error) => { setError(e.message); },
  });

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    create.mutate();
  };

  const pending = (list.data ?? []).filter((i) => i.role === role);
  const busy = create.isPending || revoke.isPending || reissue.isPending;

  return (
    <div className="flex flex-col gap-3">
      <form onSubmit={onSubmit} className="flex flex-col gap-2 sm:flex-row sm:items-end">
        <label className="cq-label flex-1">
          <span>{t("staffInvite.nameLabel")}</span>
          <input
            type="text"
            maxLength={200}
            value={name}
            onChange={(e) => { setName(e.target.value); }}
            className="cq-field"
          />
        </label>
        <Button type="submit" variant="outline" disabled={busy}>
          {t(`staffInvite.create.${kind}`)}
        </Button>
      </form>

      {error ? (
        <p className="cq-alert" role="alert">
          {error}
        </p>
      ) : null}

      {issued ? (
        <InvitationCodeCard
          invitation={issued}
          onDismiss={() => { setIssued(null); }}
        />
      ) : null}

      {list.isError ? (
        <p className="cq-alert" role="alert">
          {t("staffInvite.loadError")}
        </p>
      ) : pending.length > 0 ? (
        <div className="flex flex-col gap-1">
          <h4 className="text-sm font-medium">{t("staffInvite.pendingTitle")}</h4>
          <ul className="flex flex-col gap-1">
            {pending.map((i) => (
              <li key={i.invitationId} className="flex flex-wrap items-center justify-between gap-2 text-sm">
                <span>
                  {i.displayName ?? t(`staffInvite.role.${i.role}`)}
                  <span className="ms-2 text-xs text-muted-foreground">
                    {i.expired ? t("staffInvite.expired") : t("staffInvite.pending")}
                  </span>
                </span>
                <span className="flex gap-1">
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={busy}
                    onClick={() => { reissue.mutate(i.invitationId); }}
                  >
                    {t("staffInvite.reissue")}
                  </Button>
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    disabled={busy}
                    onClick={() => { revoke.mutate(i.invitationId); }}
                  >
                    {t("staffInvite.revoke")}
                  </Button>
                </span>
              </li>
            ))}
          </ul>
        </div>
      ) : null}
    </div>
  );
}
