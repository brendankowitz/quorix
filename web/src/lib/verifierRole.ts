/** The platform's codes for a change of the trusted verifier role, in words. */
export const verifierRoleChanges: Readonly<Record<string, string>> = {
  verifier_role_granted: "Granted",
  verifier_role_paused: "Paused by the operator",
  verifier_role_paused_accuracy: "Paused for low accuracy",
  verifier_role_paused_no_shows: "Paused for missed deadlines",
  verifier_role_reinstated: "Reinstated",
  verifier_role_revoked: "Revoked",
};
