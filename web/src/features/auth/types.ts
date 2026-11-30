export type ClinicRole =
  | "Patient"
  | "Receptionist"
  | "Doctor"
  | "ClinicOwner"
  | "SuperAdmin";

export type ClinicMembership = {
  clinicId: string;
  clinicName: string;
  role: string;
};

export type AuthUser = {
  userId: string;
  roles: string[];
  /** True until the user accepts the current Terms / Privacy Policy version (see TermsGate). */
  termsAcceptanceRequired?: boolean;
};

export type ActiveClinic = {
  id: string;
  name: string;
  roles: string[];
};

export type AuthUserResponse = {
  userId: string;
  roles: string[];
  clinicId?: string | null;
  memberships?: ClinicMembership[] | null;
  termsAcceptanceRequired?: boolean;
};

export type PublicClinicProfile = {
  clinicId: string;
  name: string;
  specialty: string;
  subdomainSlug: string;
  logoUrl?: string | null;
  primaryColor?: string | null;
  secondaryColor?: string | null;
  priorityMode?: string;
};

export type LoginResult =
  | { kind: "ready"; homePath: string }
  | { kind: "choose-clinic" }
  | { kind: "find-clinic" };
