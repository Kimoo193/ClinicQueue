# spec-addendum-01.md — Patient Access, Priority Modes & Offline Patients

> **Amendment to spec.md v1.0** — May 2026
> These decisions supersede/extend the corresponding sections of the base spec.
> Apply to `spec.md`, `plan.md`, `tasks.md`, and `CLAUDE.md`.

---

## 1. Per-Clinic Priority Mode (NEW — architectural)

Clinics differ in how they handle urgency. The priority system is now a **per-clinic 
configuration**, not a fixed platform rule.

### 1.1 The three modes

```
NormalOnly           → No urgent type exists. Queue is pure arrival order.
RequestWithApproval  → Patient may REQUEST urgent; reception approves/rejects. (DEFAULT)
ReceptionOnly        → Patient cannot request. Only reception may mark a booking urgent.
```

> **Deliberately NOT offered:** "patient self-selects urgent with no approval." It 
> fails by design — every patient would choose urgent. A clinic wanting that 
> behaviour should use `ReceptionOnly` and approve freely.

### 1.2 Requirements

- **FR-110** The system shall store a `PriorityMode` setting per clinic with the 
  values `NormalOnly`, `RequestWithApproval`, `ReceptionOnly`. Default: 
  `RequestWithApproval`.
- **FR-111** In `NormalOnly`, the urgent type is unavailable everywhere: hidden in 
  the patient booking UI, hidden in the reception console, and rejected server-side 
  if requested. The 2:1 injection algorithm is inert.
- **FR-112** In `RequestWithApproval`, a patient may submit a booking with 
  `UrgencyRequested = true`. The booking enters status `UrgentPending` for the 
  urgency decision — it does NOT receive urgent priority until approved.
- **FR-113** Reception shall see pending urgency requests as a distinct, actionable 
  queue item and shall approve or reject each. Both actions are audit-logged with 
  the acting user and timestamp.
- **FR-114** A rejected urgency request does not cancel the booking — the appointment 
  simply remains Normal. The patient is notified of the outcome.
- **FR-115** In `ReceptionOnly`, the patient booking UI offers no urgency option at 
  all, and a client-submitted urgency request is rejected server-side (do not 
  silently ignore it).
- **FR-116** Only an approved (or reception-assigned) urgent appointment participates 
  in the 2:1 injection algorithm. A pending request has no effect on the queue.
- **FR-117** Changing a clinic's `PriorityMode` shall not corrupt an in-progress 
  queue session. Define and implement the transition: existing approved-urgent 
  appointments retain their status for the remainder of the active session; the new 
  mode applies to subsequent bookings.

### 1.3 Data model

```
Clinic
├── PriorityMode        enum (NormalOnly | RequestWithApproval | ReceptionOnly)
└── UrgentRatio         int (existing; ignored when PriorityMode = NormalOnly)

Appointment
├── Type                enum (Normal | Urgent)          -- effective type
├── UrgencyRequested    bool                            -- patient asked
├── UrgencyStatus       enum (None | Pending | Approved | Rejected)
├── UrgencyDecidedBy    Guid?    (User)
├── UrgencyDecidedAt    DateTime?
└── UrgencyRejectReason string?
```

**Invariant:** `Type = Urgent` if and only if `UrgencyStatus = Approved` OR the 
appointment was created as urgent directly by reception. Never derive urgency from 
`UrgencyRequested` alone.

---

## 2. Offline Patients — Reception-Created Accounts (NEW)

Many patients (especially older ones) have no smartphone. Reception must be able to 
serve them without excluding them from the system.

### 2.1 Requirements

- **FR-120** Reception shall create a patient record with **name + phone only** — no 
  password, no email required. The account is a valid patient identity with a full 
  medical file; it simply has no login credentials yet.
- **FR-121** Reception shall search existing patients by **name or phone** to re-book 
  a returning patient. This search is scoped to the reception's own clinic (tenant 
  isolation applies).
- **FR-122** A reception-created patient is flagged as `HasAppAccess = false`. The 
  reception console must display this clearly so staff know the patient will NOT 
  receive notifications and must be informed verbally or by phone call.
- **FR-123** The system shall never send a queue notification to a patient with no 
  app access — and must not silently queue an undeliverable notification. Reception 
  is the delivery channel for these patients.
- **FR-124** **Account claiming:** if a person later registers with a phone number 
  that already exists as a reception-created record, the system shall offer to 
  activate that existing account rather than creating a duplicate. On successful 
  verification, the person sets a password and inherits the full existing history 
  (appointments, medical file). `HasAppAccess` becomes `true`.
- **FR-125** The system shall prevent duplicate patient records for the same phone 
  number within a clinic.

### 2.2 Data model

```
User
├── HasAppAccess        bool     -- false = reception-created, no credentials
├── PasswordHash        string?  -- nullable for reception-created records
└── CreatedByUserId     Guid?    -- which receptionist created this record
```

### 2.3 Security note

Account claiming is an **identity-takeover surface**. A reception-created record 
carries a real medical file. Claiming must verify control of the phone number — do 
not allow a claim on the strength of "I know this phone number" alone. If OTP is out 
of scope for the MVP, then account claiming must require **in-clinic reception 
confirmation** (reception verifies the person, then triggers activation). Do not ship 
a self-service claim without a verification step.

---

## 3. Patient Medical Visibility — Restricted (REVISION of FR-086)

The doctor's clinical notes are written for the doctor, in professional shorthand. 
Exposing them to patients causes real harm (self-diagnosis panic on a working 
hypothesis) and degrades the record (a doctor who knows the patient reads her notes 
writes more guardedly).

### 3.1 What the patient CAN see

- Visit dates and which clinic
- Prescriptions — **only when the doctor chose to record them** (the doctor writes on 
  paper; recording in the system is optional)
- Follow-up dates
- Their own profile: blood type, chronic conditions, known allergies, current 
  medications

### 3.2 What the patient CANNOT see

- Diagnosis
- Doctor's clinical notes
- Pinned notes (the doctor's private reminders about the patient)
- Preliminary suspicions / working hypotheses

### 3.3 Requirements

- **FR-126** Diagnosis, clinical notes, and pinned notes shall be excluded from every 
  patient-facing API response. This is enforced **server-side at the DTO boundary** — 
  never by hiding fields in the UI.
- **FR-127** A patient requesting a visit record shall receive only the fields in 3.1. 
  Attempting to access restricted fields returns them absent, not empty-string.
- **FR-128** This restriction is a release gate: an automated test must assert that no 
  patient-role API response ever contains a diagnosis, clinical note, or pinned note 
  field — for any endpoint.

> **Gynaecology-specific sensitivity:** records in this specialty may include 
> miscarriage, ectopic pregnancy, and other socially sensitive history. A patient may 
> open the app in front of family. Restricting clinical detail is not paternalism — it 
> is a safety decision.

---

## 4. Doctor Consultation Screen — Zero-Friction Principle (REVISION)

The doctor has ~5 minutes per patient and writes her prescription **by hand on paper**. 
The system is a **record**, not a data-entry tool.

- **FR-129** The doctor shall be able to complete a consultation and advance the queue 
  **without entering any data**. Every field on the consultation screen is optional. 
  No validation may block advancing to the next patient.
- **FR-130** The consultation screen shall offer a **single free-text field** for the 
  visit record — not a structured prescription form. The doctor writes in her own 
  words, or writes nothing.
- **FR-131** The doctor may write a **pinned note** about a patient (collapsed by 
  default) that surfaces prominently every time that patient's file is opened. Pinned 
  notes are never visible to the patient (see FR-126).
- **FR-132** Allergies shall be displayed as an unmissable alert on the consultation 
  screen when present — and the element shall not render at all when the patient has 
  no allergies.
- **FR-133** The consultation screen shall auto-save drafts. A browser refresh 
  mid-consultation must not lose the doctor's typing.
- **FR-134** Viewing a patient's full history shall open in a side panel/drawer — it 
  must NOT navigate away from the consultation screen.
- **FR-135** "Save" and "Call next patient" are **separate** actions. The doctor often 
  saves while the patient is still talking.
- **FR-136** The emergency pause control shall be positioned away from the primary 
  "next patient" action to prevent accidental activation.

---

## 5. Patient Capabilities — Explicit Boundaries

### The patient MAY
- View their live queue position (count ahead — never a time estimate)
- Book, view, and cancel their own appointments
- Request urgent status **only when the clinic's PriorityMode allows it**
- View their restricted medical record (§3.1)
- Book on behalf of a registered dependent

### The patient MAY NOT
- Choose or alter their queue number
- Grant themselves urgent status (approval is always reception's decision)
- See any other patient's name or data
- Edit their own medical record
- Choose a clock time — this is a queue, not a time-slot booking system

---

## 6. New/Changed Requirements — Summary

| ID | Area | Change |
|---|---|---|
| FR-110 → FR-117 | Priority | Per-clinic PriorityMode (3 modes) + request/approval flow |
| FR-120 → FR-125 | Offline patients | Reception-created accounts, patient search, account claiming |
| FR-126 → FR-128 | Privacy | Restrict clinical detail from patient-facing responses (server-side) |
| FR-129 → FR-136 | Doctor UX | Zero-friction consultation screen |
| FR-041 | Booking | **REVISED** — urgency is a *request*, gated by clinic PriorityMode |
| FR-086 | Medical | **REVISED** — patient sees prescriptions/dates, not diagnosis/notes |

---

## 7. Implementation Notes

- `PriorityMode` must be respected in **three places**: the patient booking UI, the 
  reception console, and **server-side validation**. A client that submits an urgency 
  request to a `NormalOnly` clinic must be rejected, not silently ignored.
- Patient search (FR-121) is a new reception capability that was absent from the base 
  spec — it is essential for the offline-patient flow and should be treated as MVP.
- The `HasAppAccess = false` flag must suppress notification enqueueing entirely 
  (FR-123). Do not create outbox rows that can never be delivered.
- FR-128 (no clinical detail in patient responses) is a **release gate** on the same 
  footing as the tenant-isolation tests.
