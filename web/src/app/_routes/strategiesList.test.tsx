import { renderToStaticMarkup } from "react-dom/server";
import { beforeEach, describe, expect, it, vi } from "vitest";

const getStrategies = vi.hoisted(() => vi.fn());
const loadStrategies = vi.hoisted(() => vi.fn());

vi.mock("@/lib/api", async (original) => ({ ...(await original<object>()), getQuorixApi: () => ({ getStrategies }) }));
vi.mock("next/headers", () => ({ headers: async () => new Headers() }));
vi.mock("@/lib/api/loaders", () => ({ loadStrategies }));
vi.mock("next/navigation", () => ({ usePathname: () => "/strategies" }));

const { renderStrategiesList } = await import("./strategiesList");

const empty = { items: [], nextCursor: null };

describe("renderStrategiesList", () => {
  beforeEach(() => {
    getStrategies.mockReset().mockResolvedValue(empty);
    loadStrategies.mockReset().mockResolvedValue(empty);
  });

  it.each([
    ["characters no cursor has", "nope!"],
    ["more than 1,024 characters", "a".repeat(1025)],
  ])("answers a cursor with %s as an expired link, without a request to the API", async (_, cursor) => {
    const html = renderToStaticMarkup(await renderStrategiesList("configured", cursor));

    expect(html).toContain("This link is no longer valid");
    expect(getStrategies).not.toHaveBeenCalled();
    expect(loadStrategies).not.toHaveBeenCalled();
  });

  it("sends a well-formed cursor on as it is", async () => {
    await renderStrategiesList("configured", "AZaz09_-");

    expect(getStrategies).toHaveBeenCalledExactlyOnceWith("AZaz09_-");
    expect(loadStrategies).not.toHaveBeenCalled();
  });
});
