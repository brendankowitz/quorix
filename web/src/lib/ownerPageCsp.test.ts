import { describe, expect, it } from "vitest";
import { isOwnerPage, ownerPageCsp } from "./ownerPageCsp";

const directives = (policy: string) => Object.fromEntries(policy.split("; ").map((d) => [d.slice(0, d.indexOf(" ")), d.slice(d.indexOf(" ") + 1)]));

describe("ownerPageCsp", () => {
  it("runs script only with the nonce, and calls only this site and the API", () => {
    const policy = directives(ownerPageCsp({ nonce: "abc123", apiOrigin: "https://api.quorix.example" }));
    expect(policy["script-src"]).toBe("'nonce-abc123' 'strict-dynamic'");
    expect(policy["connect-src"]).toBe("'self' https://api.quorix.example");
    expect(policy["img-src"]).toBe("'self' data:");
    expect(policy["default-src"]).toBe("'self'");
    expect(policy["object-src"]).toBe("'none'");
    expect(policy["base-uri"]).toBe("'none'");
    expect(policy["frame-ancestors"]).toBe("'none'");
    expect(policy["style-src"]).toBe("'self' 'nonce-abc123'");
  });

  it("never allows inline or evaluated script in production", () => {
    const policy = ownerPageCsp({ nonce: "n", apiOrigin: "https://api.quorix.example" });
    expect(directives(policy)["script-src"]).not.toMatch(/unsafe|https?:|\*/);
  });

  it("allows only this site when there is no API (the sample site)", () => {
    expect(directives(ownerPageCsp({ nonce: "n", apiOrigin: null }))["connect-src"]).toBe("'self'");
  });

  it("lets the development server evaluate and open its reload socket, and nothing else", () => {
    const policy = directives(ownerPageCsp({ nonce: "n", apiOrigin: null, development: true }));
    expect(policy["script-src"]).toBe("'nonce-n' 'strict-dynamic' 'unsafe-eval'");
    expect(policy["connect-src"]).toBe("'self' ws:");
  });
});

describe("isOwnerPage", () => {
  it.each(["/account", "/moderation", "/claim/038MNJWNTEWMW"])("is true for %s", (path) => expect(isOwnerPage(path)).toBe(true));
  it.each(["/", "/accounts", "/account/x", "/claim", "/claim/a/b", "/moderation/x", "/rules", "/theses/th_1"])("is false for %s", (path) => expect(isOwnerPage(path)).toBe(false));
});
