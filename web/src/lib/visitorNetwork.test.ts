import { describe, expect, it, vi } from "vitest";

const forwardedFor = vi.hoisted(() => ({ value: null as string | null }));
vi.mock("next/headers", () => ({ headers: async () => new Headers(forwardedFor.value === null ? {} : { "X-Forwarded-For": forwardedFor.value }) }));

const { networkOf, visitorKey } = await import("./visitorNetwork");

describe("networkOf", () => {
  it.each([
    ["203.0.113.7", "203.0.113.7"],
    ["198.51.100.9, 203.0.113.7", "203.0.113.7"],
    ["198.51.100.9,2001:db8::1 , 203.0.113.7:4711", "203.0.113.7"],
    ["2001:DB8:1:2:3:4:5:6", "2001:db8:1:2::/64"],
    ["2001:db8:1:2::ffff", "2001:db8:1:2::/64"],
    ["2001:db8::1", "2001:db8:0:0::/64"],
    ["[2001:db8:1:2::9]:4711", "2001:db8:1:2::/64"],
    ["::ffff:203.0.113.7", "203.0.113.7"],
    ["::ffff:cb00:7107", "203.0.113.7"],
  ])("takes the last entry of %s as %s", (header, network) => {
    expect(networkOf(header)).toBe(network);
  });

  it.each([null, "", "203.0.113.7,", "203.0.113.7, unknown", "203.0.113", "127.0.0.1", "::1", "::ffff:127.0.0.1", "fe80::1%eth0"])("finds no visitor in %s", (header) => {
    expect(networkOf(header)).toBeUndefined();
  });
});

describe("visitorKey", () => {
  it("is the same for one network, another for the next, and holds no address", async () => {
    forwardedFor.value = "2001:db8:1:2::1";
    const key = await visitorKey();
    forwardedFor.value = "2001:db8:1:2:ffff::9";
    expect(await visitorKey()).toBe(key);
    expect(key).toMatch(/^[A-Za-z0-9+/]{43}=$/);

    forwardedFor.value = "2001:db8:1:3::1";
    expect(await visitorKey()).not.toBe(key);
  });

  it("is undefined without the header", async () => {
    forwardedFor.value = null;
    expect(await visitorKey()).toBeUndefined();
  });
});
