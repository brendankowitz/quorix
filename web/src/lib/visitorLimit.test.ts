import { expect, it, vi } from "vitest";
import { createVisitorLimit, tooManyRequests } from "./visitorLimit";

it("refuses a visitor over the limit until their first load is a minute old, and nobody else", () => {
  let now = 0;
  const secondsToWait = createVisitorLimit(3, () => now);
  for (const at of [0, 10_000, 20_000]) {
    now = at;
    expect(secondsToWait("a")).toBe(0);
  }
  now = 30_500;
  expect(secondsToWait("a")).toBe(30);
  expect(secondsToWait("b")).toBe(0);
  now = 59_999;
  expect(secondsToWait("a")).toBe(1);

  // The refused loads were not counted.
  now = 60_000;
  expect(secondsToWait("a")).toBe(0);
  expect(secondsToWait("a")).toBe(10);
});

it("says how long to wait, in the page and in the header", async () => {
  const response = tooManyRequests(17);
  expect(response.status).toBe(429);
  expect(response.headers.get("retry-after")).toBe("17");
  expect(response.headers.get("cache-control")).toBe("no-store");
  expect(await response.text()).toContain("Try again in 17 seconds.");
  expect(await tooManyRequests(1).text()).toContain("Try again in 1 second.");
});

it("looks at one visitor's own loads only, and forgets visitors after a quiet minute", () => {
  let now = 0;
  const secondsToWait = createVisitorLimit(2, () => now);
  secondsToWait("early");
  const visitors = Array.from({ length: 20_000 }, (_, i) => `v${i}`);
  now = 1;
  for (const visitor of visitors) {
    secondsToWait(visitor);
  }
  const passes = vi.spyOn(Map.prototype, "delete");
  const looks = vi.spyOn(Array.prototype, "filter");
  try {
    // With 20,000 others on record: one entry looked at for the visitor's own loads, none for the others'.
    secondsToWait("v7");
    expect(looks).toHaveBeenCalledTimes(1);
    expect(looks.mock.contexts[0]).toEqual([1]);

    // A minute on, whoever has been quiet is dropped, once.
    now = 60_000;
    passes.mockClear();
    secondsToWait("v7");
    expect(passes.mock.calls.filter(([key]) => key !== "v7")).toEqual([["early"]]);
  } finally {
    vi.restoreAllMocks();
  }
});
