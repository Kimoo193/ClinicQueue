export type VolumeReport = {
  series: Array<{ date: string; count: number }>;
};

export type AbsenceRateReport = {
  absenceRate: number;
};

export type PeakHoursReport = {
  peakDays: string[];
  peakHours: number[];
};

export type RevenueReport = {
  depositRevenue: number;
};

async function parseError(response: Response): Promise<string> {
  try {
    const body = (await response.json()) as { detail?: string; title?: string };
    return body.detail ?? body.title ?? response.statusText;
  } catch {
    return response.statusText;
  }
}

function reportQuery(from?: string, to?: string, period?: string): string {
  const params = new URLSearchParams();
  if (from) params.set("from", `${from}T00:00:00.000Z`);
  if (to) params.set("to", `${to}T23:59:59.999Z`);
  if (period) params.set("period", period);
  const qs = params.toString();
  return qs ? `?${qs}` : "";
}

export async function getVolumeReport(
  clinicId: string,
  opts: { from?: string; to?: string; period?: string },
): Promise<VolumeReport> {
  const response = await fetch(
    `/api/v1/clinics/${clinicId}/reports/volume${reportQuery(opts.from, opts.to, opts.period)}`,
    { credentials: "include" },
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as VolumeReport;
}

export async function getAbsenceRateReport(
  clinicId: string,
  opts: { from?: string; to?: string },
): Promise<AbsenceRateReport> {
  const response = await fetch(
    `/api/v1/clinics/${clinicId}/reports/absence-rate${reportQuery(opts.from, opts.to)}`,
    { credentials: "include" },
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as AbsenceRateReport;
}

export async function getPeakHoursReport(
  clinicId: string,
  opts: { from?: string; to?: string },
): Promise<PeakHoursReport> {
  const response = await fetch(
    `/api/v1/clinics/${clinicId}/reports/peak-hours${reportQuery(opts.from, opts.to)}`,
    { credentials: "include" },
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as PeakHoursReport;
}

export async function getRevenueReport(
  clinicId: string,
  opts: { from?: string; to?: string },
): Promise<RevenueReport> {
  const response = await fetch(
    `/api/v1/clinics/${clinicId}/reports/revenue${reportQuery(opts.from, opts.to)}`,
    { credentials: "include" },
  );
  if (!response.ok) throw new Error(await parseError(response));
  return (await response.json()) as RevenueReport;
}
