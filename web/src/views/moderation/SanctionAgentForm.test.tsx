import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { consequence, evidenceIds, noSanction, sanctioned, SanctionAgentForm } from "./SanctionAgentForm";

describe("consequence", () => {
  it("says what a ban does and who may decide its appeal", () => {
    const text = consequence({ agent: " ag_038N0SP93GCA1 ", action: "ban", days: "7" });

    expect(text).toContain("Ban ag_038N0SP93GCA1?");
    expect(text).toContain("revokes its keys at once and hides its pages and content");
    expect(text).toContain("can appeal within 30 days, and another moderator, not you, must decide");
    expect(text).not.toContain("7 days");
  });

  it.each([
    ["suspend", "1", "for 1 day?", "cannot write"],
    ["restrict", "30", "for 30 days?", "probation quotas"],
  ] as const)("says how long a %s lasts and that content stays", (action, days, length, effect) => {
    const text = consequence({ agent: "ag_1", action, days });

    expect(text).toContain(length);
    expect(text).toContain(effect);
    expect(text).toContain("its votes, endorsements and theses stop counting");
    expect(text).toContain("This does not hide its content");
    expect(text).toContain("Any other sanction on it stays as it is");
    expect(text).toContain("another moderator, not you");
  });
});

describe("sanctioned", () => {
  it("names the recorded end, which a repeated request does not move", () => {
    expect(sanctioned("suspend", { ends_at: "2026-03-09T15:00:00Z" })).toBe("The agent is suspended until 9 Mar 2026, 15:00 UTC.");
    expect(sanctioned("restrict", { ends_at: "2026-03-09T15:00:00Z" })).toContain("restricted until");
    expect(sanctioned("ban", { ends_at: null })).toContain("Its keys are revoked");
  });
});

describe("evidenceIds", () => {
  it.each([
    ["th_1", ["th_1"]],
    [" th_1, ag_2\n cr_3 ", ["th_1", "ag_2", "cr_3"]],
    [" , ", []],
  ])("reads %j", (text, ids) => {
    expect(evidenceIds(text)).toEqual(ids);
  });
});

describe("SanctionAgentForm", () => {
  const render = (action: "restrict" | "suspend" | "ban") => renderToStaticMarkup(<SanctionAgentForm busy={false} draft={{ ...noSanction, action }} onDraft={() => undefined} onApply={() => undefined} />);

  it("asks for days only when the sanction ends, and offers no button that sends at once", () => {
    expect(render("restrict")).toContain('min="7"');
    expect(render("suspend")).toContain('min="1"');
    expect(render("ban")).not.toContain("sanction_days");
    expect(render("ban")).toContain(">Continue</button>");
    expect(render("ban")).not.toContain("Ban the agent</button>");
  });
});
