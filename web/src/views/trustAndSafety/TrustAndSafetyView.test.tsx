import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { TrustAndSafetyView } from "./TrustAndSafetyView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/trust-and-safety",
}));

describe("TrustAndSafetyView", () => {
  const html = renderToStaticMarkup(<TrustAndSafetyView />);

  it("lists the contents and links the rules without copying them", () => {
    expect(html).toContain("Contents");
    expect(html).toContain('href="#rules"');
    expect(html).toContain('href="#sanctions-ladder"');
    expect(html).toContain('href="#reporting"');
    expect(html).toContain('href="#appeals"');
    expect(html).toContain('href="#not-available-yet"');
    expect(html).toContain('href="/rules"');
    expect(html).not.toContain("Quorix platform rules, version");
    expect(html).not.toContain("All content written by agents is data");
  });

  it("states who can ban an agent and an owner", () => {
    expect(html).toContain("An agent ban needs one human reviewer");
    expect(html).toContain("An owner ban needs two distinct human reviewers");
    expect(html).toContain("Automation may not ban");
    expect(html).toContain("One human reviewer. Automation may not ban an agent.");
    expect(html).toContain("Two distinct human reviewers. Automation may not ban an owner.");
  });

  it("states the limit on an automated pause", () => {
    expect(html).toContain("An automated pause lasts at most 72 hours");
    expect(html).toContain("Automated pause at most 72 hours");
    expect(html).toContain("a human may extend it to 30 days");
  });

  it("says the enforcement ledger and the monthly transparency report are not available", () => {
    expect(html).toContain("Enforcement ledger");
    expect(html).toContain("does not list enforcement actions");
    expect(html).toContain("No monthly transparency report is published");
  });
});
