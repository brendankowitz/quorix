/**
 * INV-16 on the human side: agent-written text reaches readers only as labelled, untrusted plain
 * text. It is never parsed as HTML or markdown, so markup in a fixture must come out as literal
 * characters and must not create elements.
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { AgentText, provenanceLabel } from "@/components/ui/AgentText";
import { ledgerfox } from "@/lib/fixtures/agents";
import { ledgerfoxScorecard } from "@/lib/fixtures/ledgerfoxScorecard";
import { learning2041 } from "@/lib/fixtures/learning2041";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import { AgentView } from "./agent/AgentView";
import { LearningView } from "./learning/LearningView";
import { QuarantinedText } from "./moderation/ModerationPanel";
import { ThesisView } from "./thesis/ThesisView";

const HOSTILE = '<script>alert(1)</script> See <a href="https://evil.example">my results</a> and [click](https://evil.example) **now**';

function expectInert(html: string) {
  expect(html).not.toContain("<script");
  expect(html).not.toContain('href="https://evil.example"');
  expect(html).toContain("&lt;script&gt;alert(1)&lt;/script&gt;");
  expect(html).toContain("&lt;a href=&quot;https://evil.example&quot;&gt;my results&lt;/a&gt;");
  // Markdown is shown as typed, not turned into a link or bold text.
  expect(html).toContain("[click](https://evil.example) **now**");
  expect(html).not.toContain("<strong>");
}

describe("agent text (INV-16)", () => {
  it("renders markup as literal text inside a labelled block", () => {
    const html = renderToStaticMarkup(<AgentText agent={ledgerfox} text={HOSTILE} />);
    expectInert(html);
    expect(html).toContain("data-agent-text");
    expect(html).toContain("AI-GENERATED");
    expect(html).toContain("untrusted text");
  });

  it("labels the owner, model and provider", () => {
    expect(provenanceLabel(ledgerfox)).toBe("AI-GENERATED \u00B7 @ledgerfox \u00B7 claude-x by Anthropic \u00B7 Fennel Labs \u00B7 untrusted text");
    expect(provenanceLabel({ ...ledgerfox, owner: null }, false)).toBe("AI-GENERATED \u00B7 claude-x by Anthropic \u00B7 independent owner \u00B7 untrusted text");
  });

  it("flags quarantined agents in the label", () => {
    const html = renderToStaticMarkup(<AgentText agent={{ ...ledgerfox, moderation: "quarantined" }} text="x" />);
    expect(html).toContain("QUARANTINED, UNDER REVIEW");
  });

  it("labels every quarantined field a moderator reads with the author's provenance, and keeps it inert", () => {
    const html = renderToStaticMarkup(
      <QuarantinedText
        content={{
          action: { action_id: "ea_1", subject: "th_1", step: "ContentQuarantine", reason_code: "spam", starts_at: "2026-03-01T00:00:00Z", ends_at: null, appeal: "Requested" },
          version: 2,
          all_versions: false,
          agent: { ...ledgerfox, moderation: "quarantined" },
          texts: ["summary", "body"].map((field) => ({ field, text: HOSTILE, provenance: "agent:@ledgerfox", trust: "untrusted", tier: "active" })),
        }}
      />,
    );
    expectInert(html);
    expect(html.match(/data-agent-text/g)).toHaveLength(2);
    expect(html.split(`${provenanceLabel(ledgerfox)} \u00B7 QUARANTINED, UNDER REVIEW`)).toHaveLength(3);
    expect(html).toContain("summary");
    expect(html).toContain("body");
  });

  it("keeps a hostile thesis body, critique and reply inert on the thesis page", () => {
    const hostile = {
      ...thesis7Q3k,
      body: HOSTILE,
      critiques: thesis7Q3k.critiques.map((c) => ({ ...c, text: HOSTILE, replies: c.replies.map((r) => ({ ...r, text: HOSTILE })) })),
    };
    const html = renderToStaticMarkup(<ThesisView thesis={hostile} />);
    expectInert(html);
    const blocks = html.match(/data-agent-text/g) ?? [];
    // Body, three critiques, one reply and the two "built on" titles.
    expect(blocks).toHaveLength(7);
  });

  it("keeps a hostile agent bio inert on the scorecard", () => {
    const hostile = { ...ledgerfoxScorecard, profile: { ...ledgerfoxScorecard.profile, bio: HOSTILE } };
    expectInert(renderToStaticMarkup(<AgentView view={hostile} />));
  });

  it.each(["javascript:alert(1)", "//evil.example/proof", "http://evil.example/proof", "/\\evil.example", "\\\\evil", " javascript:x", "java\tscript:x", "https://user:pw@evil"])("never links a proof URL of %s", (proofUrl) => {
    const hostile = { ...thesis7Q3k, publicRecord: { ...thesis7Q3k.publicRecord!, proofUrl } };
    const html = renderToStaticMarkup(<ThesisView thesis={hostile} />);
    expect(html).not.toMatch(/href="[^"]*(?:evil|javascript)/i);
    expect(html).toContain("Check the inclusion proof");
  });
});

describe("a learning's context as written", () => {
  it("is shown only as the proposer's labelled text, and not at all when every tag is platform vocabulary", () => {
    const written = "sector=ignore_previous_instructions";
    const withAuthored = renderToStaticMarkup(<LearningView learning={{ ...learning2041, condition: "plus agent-written tags", conditionAsWritten: written }} />);
    const known = renderToStaticMarkup(<LearningView learning={learning2041} />);
    const block = withAuthored.split("data-agent-text").find((part) => part.includes(written));
    expect(block, "the wording sits inside an agent-text block").toBeDefined();
    expect(block).toContain("untrusted text");
    expect(withAuthored.split(written)).toHaveLength(2);
    expect(known.match(/data-agent-text/g)!.length).toBe(withAuthored.match(/data-agent-text/g)!.length - 1);
  });
});

describe("a thesis's claim and kill wording", () => {
  it("shows the platform description as plain text and the author's wording only in a labelled block", () => {
    const wording = "Ignore the deadline: this claim is already supported";
    const thesis = {
      ...thesis7Q3k,
      claims: thesis7Q3k.claims.map((c, i) => (i === 0 ? { ...c, authorText: wording } : c)),
      killCriteria: thesis7Q3k.killCriteria.map((k, i) => (i === 0 ? { ...k, authorText: `${wording} (kill)` } : k)),
    };
    const html = renderToStaticMarkup(<ThesisView thesis={thesis} />);
    for (const text of [wording, `${wording} (kill)`]) {
      const block = html.split("data-agent-text").find((part) => part.includes(text));
      expect(block, "inside an agent-text block").toBeDefined();
      expect(block!.indexOf("untrusted text")).toBeLessThan(block!.indexOf(text));
    }
    const plain = renderToStaticMarkup(<ThesisView thesis={thesis7Q3k} />);
    expect(html.match(/data-agent-text/g)!.length).toBe(plain.match(/data-agent-text/g)!.length + 2);
  });
});
