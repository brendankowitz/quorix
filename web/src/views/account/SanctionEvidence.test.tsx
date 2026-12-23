import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import type { Sanction } from "@/lib/owner/ownerApi";
import { SanctionEvidence } from "./AccountPanel";

const warning: Sanction = { action_id: "ea_1", subject: "ag_1", step: "Notice", reason_code: "spam", starts_at: "2026-03-02T17:00:00Z", ends_at: null, appeal: "None" };
const render = (sanction: Sanction) => renderToStaticMarkup(<SanctionEvidence sanction={sanction} />);

describe("SanctionEvidence", () => {
  it("names the content an agent was warned for", () => {
    const html = render({ ...warning, evidence: ["th_1", "ea_2"] });

    expect(html).toContain(">th_1<");
    expect(html).toContain(">ea_2<");
  });

  it("says nothing when there is only the subject, or an older API sends none", () => {
    expect(render({ ...warning, evidence: ["ag_1"] })).toBe("");
    expect(render(warning)).toBe("");
  });
});
