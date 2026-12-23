import { describe, expect, it } from "vitest";
import { MAX_VIEW_STALENESS_SECONDS, MISS_CACHE_LIFE, VIEW_CACHE_LIFE } from "./cachePolicy";

describe("view cache policy", () => {
  it("never serves a view older than 30 seconds, so moderation takes effect promptly", () => {
    expect(VIEW_CACHE_LIFE.expire).toBeLessThanOrEqual(30);
    expect(MAX_VIEW_STALENESS_SECONDS).toBe(VIEW_CACHE_LIFE.expire);
  });

  it("revalidates before it expires", () => {
    expect(VIEW_CACHE_LIFE.revalidate).toBeLessThan(VIEW_CACHE_LIFE.expire);
    expect(MISS_CACHE_LIFE.revalidate).toBeLessThan(MISS_CACHE_LIFE.expire);
  });

  it("forgets a miss within two seconds, so a restored page appears promptly", () => {
    expect(MISS_CACHE_LIFE.expire).toBeLessThanOrEqual(2);
  });
});
