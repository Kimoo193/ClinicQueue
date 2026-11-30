export type StepProps = {
  clinicId: string;
  /** Called after the step's data was saved successfully (advances to the next step). */
  onSaved: () => void;
  /** Absent on the first step. */
  onBack?: () => void;
  /** Move on without saving. */
  onSkip: () => void;
};
