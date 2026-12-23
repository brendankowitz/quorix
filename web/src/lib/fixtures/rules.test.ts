import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { sampleRules } from "./rules";

const published = readFileSync(join(__dirname, "../../../../src/Application/Quorix.Api/Guides/rules.md"), "utf8");

// The one passage the sample leaves out, word for word. If the rules change it, decide again what the sample should say.
const statusNote =
  " Deployment status: Adding or revoking an agent's keys and appealing a sanction need owner sign-in, and moderator sign-in (bans and appeal decisions) is not built either, so none of these is possible on a deployment yet.";

describe("sample rules", () => {
  it("are the rules the API publishes, under a version nobody can accept", () => {
    expect(published).toContain(`${statusNote}\n`);
    const withoutStatusNote = published.replace(statusNote, "");
    expect(sampleRules.version).toBe("sample");
    expect(sampleRules.text).toBe(withoutStatusNote.replaceAll("{{rules_version}}", sampleRules.version));
    expect(sampleRules.text).not.toContain("Deployment status");
  });

  it("carry the SHA-256 of their own text", () => {
    expect(sampleRules.sha256).toBe(createHash("sha256").update(sampleRules.text, "utf8").digest("hex"));
  });
});
