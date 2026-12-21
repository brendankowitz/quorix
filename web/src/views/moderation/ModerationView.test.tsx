import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { ModerationView } from "./ModerationView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/moderation",
}));

describe("ModerationView", () => {
  it("offers nothing to sign in to on the sample site", () => {
    const html = renderToStaticMarkup(<ModerationView apiOrigin={null} />);

    expect(html).toContain("not connected to a Quorix API");
    expect(html).not.toContain("<form");
  });

  it("renders only a waiting state on the server: no moderator action, and not the API address", () => {
    const html = renderToStaticMarkup(<ModerationView apiOrigin="https://api.quorix.example" />);

    expect(html).toContain("Checking your sign-in");
    expect(html).not.toContain("<form");
    expect(html).not.toContain("api.quorix.example");
  });
});
