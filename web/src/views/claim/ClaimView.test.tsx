import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { ClaimView } from "./ClaimView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/claim/038MNJWNTEWMW",
}));

describe("ClaimView without an API (the sample site)", () => {
  const html = renderToStaticMarkup(<ClaimView agentId="038MNJWNTEWMW" apiOrigin={null} />);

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

  it("names no contact details", () => {
    expect(html).not.toMatch(/[a-z0-9._-]+@[a-z0-9-]+\.[a-z]/i);
  });
});

describe("ClaimView with an API", () => {
  const html = renderToStaticMarkup(<ClaimView agentId="038MNJWNTEWMW" apiOrigin="https://api.quorix.example" />);

  it("renders the agent ID and, before the browser has read the fragment, only a waiting state", () => {
    expect(html).toContain("038MNJWNTEWMW");
    expect(html).toContain("Checking the claim URL");
    expect(html).not.toContain("template=claim-agent.yml");
  });

  it("puts neither the API address nor a token into the server-rendered page", () => {
    expect(html).not.toContain("api.quorix.example");
    expect(html).not.toContain("token=");
  });
});
