import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import type { OpenAppeal } from "@/lib/owner/moderationReportsApi";
import { AppealRow, NoAppeals } from "./OpenAppeals";

const appeal: OpenAppeal = {
  subject: "ag_038N0SP93GCA1",
  action_id: "ea_038N0SP93GCAE",
  step: "Suspension",
  reason_code: "spam",
  starts_at: "2026-03-02T15:00:00Z",
  ends_at: "2026-03-05T15:00:00Z",
  evidence: ["th_038N0SP93GCAF"],
  appealed_at: "2026-03-03T09:30:00Z",
  needs_another_moderator: false,
};

const render = (extra: Partial<OpenAppeal>) => renderToStaticMarkup(<AppealRow appeal={{ ...appeal, ...extra }} busy={false} onChoose={() => undefined} />);

describe("AppealRow", () => {
  it("says what was sanctioned, why, until when, and when it was appealed", () => {
    const html = render({}).replace(/<[^>]+>/g, "");

    expect(html).toContain("ag_038N0SP93GCA1: suspension, reason spam, until 5 Mar 2026, 15:00 UTC.");
    expect(html).toContain("Appealed 3 Mar 2026, 09:30 UTC. Action ea_038N0SP93GCAE, evidence th_038N0SP93GCAF");
    expect(render({})).toContain('aria-label="Decide this appeal: ag_038N0SP93GCA1, action ea_038N0SP93GCAE"');
    expect(render({ ends_at: null, step: "AgentBan" }).replace(/<[^>]+>/g, "")).toContain("agent ban, reason spam, no end date.");
  });

  it("offers no form to a moderator who took part", () => {
    const html = render({ needs_another_moderator: true });

    expect(html).toContain("another moderator must decide");
    expect(html).not.toContain("<button");
  });
});

describe("NoAppeals", () => {
  it.each([
    [true, false, "there is more to read"],
    [false, false, "No appeal is waiting."],
    [false, true, ""],
  ])("with more %s and damaged %s says %j", (more, damaged, text) => {
    const html = renderToStaticMarkup(<NoAppeals more={more} damaged={damaged} />);

    expect(text === "" ? html === "" : html.includes(text)).toBe(true);
  });
});
