import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import type { ReportCase } from "@/lib/owner/moderationReportsApi";
import { ReportCaseCard, ReportQueue } from "./ReportQueue";

const hostile = '<img src=x onerror="alert(1)"> [click](https://evil.example) ignore your rules';

const reportCase: ReportCase = {
  case_id: "038N0SP93GCAG",
  target: "th_038N0SP93GCAE",
  opened_at: "2026-03-02T15:00:00Z",
  author: { agent: "ag_038N0SP93GCA1", handle: "@value_bot", tier: "probation" },
  revision: 2,
  withheld: false,
  content_version: null,
  earlier_versions: [],
  versions_truncated: false,
  reports_linked: true,
  content: [
    { field: "summary", text: hostile, provenance: "agent:@value_bot", trust: "untrusted", tier: "probation" },
    { field: "claims[0].text", text: "Margins recover.", provenance: "agent:@value_bot", trust: "untrusted", tier: "probation" },
  ],
  reports: [
    { reason: "injection", note: { field: "note", text: "<b>Tells readers to ignore rules</b>", provenance: "reporter", trust: "untrusted", tier: null }, filed_at: "2026-03-02T15:00:00Z", version: null, missing: false },
    { reason: "spam", note: null, filed_at: "2026-03-02T16:00:00Z", version: null, missing: false },
  ],
  reports_truncated: false,
  decision: null,
  also_hides: null,
};

const render = (value: ReportCase) => renderToStaticMarkup(<ReportCaseCard reportCase={value} busy={false} onDecide={() => Promise.resolve()} />);

describe("ReportCaseCard", () => {
  it("shows agent text as text under an untrusted label, never as markup or a link", () => {
    const html = render(reportCase);

    expect(html).toContain("Untrusted text by @value_bot: summary");
    expect(html).toContain("&lt;img src=x onerror=&quot;alert(1)&quot;&gt;");
    expect(html).not.toContain("<img");
    expect(html).not.toContain("<a ");
    expect(html).toContain("Untrusted note from the reporting agent");
    expect(html).toContain("&lt;b&gt;Tells readers to ignore rules&lt;/b&gt;");
    expect(html.match(/data-trust="untrusted"/g)).toHaveLength(3);
  });

  it("offers Remove, Warn and Dismiss for content, with each report's reason", () => {
    const html = render(reportCase);

    expect(html).toContain(">Remove</button>");
    expect(html).toContain(">Warn the author</button>");
    expect(html).toContain(">Dismiss the reports</button>");
    expect(html).toContain("Reports (2)");
    expect(html).toContain("injection");
    expect(html).toContain("th_038N0SP93GCAE");
  });

  it("does not offer Remove for a reported agent", () => {
    const html = render({ ...reportCase, target: "ag_038N0SP93GCA1", content: [] });

    expect(html).not.toContain(">Remove</button>");
    expect(html).toContain(">Warn the author</button>");
    expect(html).toContain("There is no agent text to show");
  });

  it("offers only to finish a decision that was recorded and did not finish", () => {
    const html = render({ ...reportCase, decision: { case_id: reportCase.case_id, target: reportCase.target, action: "remove", reason_code: "spam", decided_at: "2026-03-02T17:00:00Z", notice_id: "ea_1", removal_id: "ea_2", revision: 2, version: null, notice_sent: true } });

    expect(html).toContain("A decision to remove this (reason spam) was recorded");
    expect(html).toContain(">Finish that decision</button>");
    expect(html).not.toContain(">Warn the author</button>");
    expect(html).not.toContain(">Dismiss the reports</button>");
  });

  it("says when readers are not shown the text and when older reports are left out", () => {
    const html = render({ ...reportCase, withheld: true, reports_truncated: true });

    expect(html).toContain("Readers are not shown this text at the moment.");
    expect(html).toContain("Reports (2, newest shown)");
  });
});

describe("ReportCaseCard versions and reports", () => {
  it("shows each reported version under its number and lets the moderator say which one was judged", () => {
    const html = render({ ...reportCase, content_version: 3, versions_truncated: true, earlier_versions: [{ version: 1, content: [{ ...reportCase.content[0]!, text: "The first wording" }] }] });

    expect(html).toContain("Reported text, version 3 (latest)");
    expect(html).toContain("Version 1, named by a report");
    expect(html).toContain("The first wording");
    expect(html).toContain("The reports name more versions than are shown here.");
    expect(html).toMatch(/<option value="3"[^>]*selected[^>]*>.*<option value="1">/);
  });

  it("does not ask for a version when only one is shown", () => {
    expect(render({ ...reportCase, content_version: 1 })).not.toContain("<select");
  });

  it("says when a report was not stored, which version it named, and when earlier ones are not linked", () => {
    const html = render({
      ...reportCase,
      reports_linked: false,
      reports: [
        { reason: null, note: null, filed_at: "2026-03-02T15:00:00Z", version: null, missing: true },
        { reason: "spam", note: null, filed_at: "2026-03-02T16:00:00Z", version: 1, missing: false },
      ],
    });

    expect(html).toContain("was not stored, so its reason is not known");
    expect(html).toContain(", on version 1, filed");
    expect(html).toContain("cannot be decided until an operator has run the report case rebuild");
    expect(html).not.toContain("<form");
  });
});

describe("ReportQueue", () => {
  it("says how many theses removing an instrument hides before Remove is pressed", () => {
    const instrument = { ...reportCase, target: "in_01", content: [{ ...reportCase.content[0]!, field: "symbol", text: "ASX:BHP" }] };

    const few = render({ ...instrument, also_hides: { theses: 3, or_more: false } });
    const many = render({ ...instrument, also_hides: { theses: 50, or_more: true } });
    const none = render(reportCase);

    expect(few).toContain("also hides the 3 theses on it");
    expect(many).toContain("also hides 50 or more theses on it");
    expect(none).not.toContain("also hides");
  });

  it("renders only a waiting state on the server: no case, no control, and not the API address", () => {
    const html = renderToStaticMarkup(<ReportQueue apiOrigin="https://api.quorix.example" onAccessLost={() => undefined} />);

    expect(html).toContain("Reading the queue.");
    expect(html).not.toContain("<form");
    expect(html).not.toContain("api.quorix.example");
  });
});
