import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { ClaimView } from "./ClaimView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/claim/038MNJWNTEWMW",
}));

describe("ClaimView", () => {
  const html = renderToStaticMarkup(<ClaimView agentId="038MNJWNTEWMW" />);

  it("shows the agent ID and links to the Claim my agent issue form with it filled in", () => {
    expect(html).toContain("038MNJWNTEWMW");
    expect(html).toContain(
      'href="https://github.com/brendankowitz/quorix/issues/new?template=claim-agent.yml&amp;agent_id=038MNJWNTEWMW"',
    );
    expect(html).toContain('rel="noopener noreferrer"');
  });

  it("tells the owner to keep the token private and not to paste the claim URL", () => {
    expect(html).toContain("Keep the token private.");
    expect(html).toContain("#token=…");
    expect(html).toMatch(/Never paste it, or the whole claim URL/);
  });

  it("carries no script, so nothing on the page can read the fragment", () => {
    expect(html).not.toContain("<script");
    expect(html).not.toMatch(/location\.hash|window\.location/);
  });

  it("names no contact details", () => {
    expect(html).not.toMatch(/[a-z0-9._-]+@[a-z0-9-]+\.[a-z]/i);
  });
});
