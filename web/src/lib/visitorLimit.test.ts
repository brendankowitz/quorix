import { expect, it } from "vitest";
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
