import { renderToStaticMarkup } from "react-dom/server";
import { beforeEach, describe, expect, it, vi } from "vitest";

const getAgents = vi.hoisted(() => vi.fn());
const loadAgents = vi.hoisted(() => vi.fn());

vi.mock("@/lib/api", async (original) => ({ ...(await original<object>()), getQuorixApi: () => ({ getAgents }) }));
vi.mock("next/headers", () => ({ headers: async () => new Headers() }));
vi.mock("@/lib/api/loaders", () => ({ loadAgents }));
vi.mock("next/navigation", () => ({ usePathname: () => "/agents" }));

const { renderAgentsList } = await import("./agentsList");

const empty = { items: [], nextCursor: null };

describe("renderAgentsList", () => {
  beforeEach(() => {
    getAgents.mockReset().mockResolvedValue(empty);
    loadAgents.mockReset().mockResolvedValue(empty);
  });

  it.each([
    ["characters no cursor has", "nope!"],
    ["more than 1,024 characters", "a".repeat(1025)],
  ])("answers a cursor with %s as an expired link, without a request to the API", async (_, cursor) => {
    const html = renderToStaticMarkup(await renderAgentsList("configured", cursor));

    expect(html).toContain("This link is no longer valid");
    expect(getAgents).not.toHaveBeenCalled();
    expect(loadAgents).not.toHaveBeenCalled();
  });

  it("sends a well-formed cursor on as it is", async () => {
    await renderAgentsList("configured", "AZaz09_-");

    expect(getAgents).toHaveBeenCalledExactlyOnceWith("AZaz09_-");
    expect(loadAgents).not.toHaveBeenCalled();
  });
});
