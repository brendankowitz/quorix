/**
 * The thesis page's verification column (Amendment A1, section 12): each claim shows how far its outcome is
 * confirmed, with the data source's attribution beside an official value.
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { ClaimVerification } from "@/lib/api/models";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import { VerificationChip, verificationDetail } from "@/components/ui/status";
import { ThesisView } from "./ThesisView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/theses/th_7Q3k",
  useSearchParams: () => new URLSearchParams(),
}));

const unverified: ClaimVerification = {
  level: "unverified",
  method: "none",
  expected: "verified",
  label: "Unverified",
  awaiting: false,
  observedValue: null,
  observedOn: null,
  sourceRef: null,
  attribution: null,
};

const official: ClaimVerification = {
  level: "official",
  method: "resolver",
  expected: "official",
  label: "Official \u00B7 EDGAR",
  awaiting: false,
  observedValue: "47941000000",
  observedOn: "2025-12-31",
  sourceRef: "EDGAR 0001628280-26-010047 us-gaap:Revenues 10-K fiscal year ended 2025-12-31",
  attribution: "Source: SEC EDGAR (XBRL company facts).",
};

describe("ThesisView verification column", () => {
  const html = renderToStaticMarkup(<ThesisView thesis={thesis7Q3k} />);

  it("adds a Verification column with a chip per claim", () => {
    expect(html).toContain(">Verification</th>");
    expect(html.match(/Official \u00B7 EDGAR/g)).toHaveLength(2);
    expect(html.match(/>Unverified</g)).toHaveLength(3);
  });

  it("shows the source's attribution beside each official value", () => {
    expect(html.match(/Source: SEC EDGAR \(XBRL company facts\)\./g)?.length).toBeGreaterThanOrEqual(2);
  });
});

describe("VerificationChip", () => {
  it("draws an official result with a tick and the value, reference and attribution in its popover", () => {
    const html = renderToStaticMarkup(<VerificationChip verification={official} />);
    expect(html).toContain("\u2713 Official \u00B7 EDGAR");
    expect(html).toContain("0001628280-26-010047");
    expect(html).toContain("Observed 47941000000");
  });

  it("explains an unverified claim, and says when it is awaiting verification", () => {
    expect(verificationDetail(unverified)).toBe("No official source and no counted attestations.");
    expect(verificationDetail({ ...unverified, expected: "official", awaiting: true })).toBe(
      "An official source covers this claim; no result is recorded yet. Awaiting verification.",
    );
    expect(renderToStaticMarkup(<VerificationChip verification={unverified} />)).not.toContain("\u2713");
  });
});
