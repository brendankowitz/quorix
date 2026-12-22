import { describe, expect, it } from "vitest";
import type { ContentQuarantine } from "@/lib/owner/ownerApi";
import { quarantinesAfterAppeal } from "./AccountPanel";

const older: ContentQuarantine = {
  action_id: "01older",
  subject: "th_older",
  reason_code: "spam",
  starts_at: "2026-03-01T00:00:00Z",
  ends_at: "2026-03-08T00:00:00Z",
  appeal: "None",
  text_visible: false,
};

describe("quarantinesAfterAppeal", () => {
  it("keeps a row loaded with Show older and shows the appealed state", () => {
    const kept = { ...older, action_id: "01kept" };
    const rows = quarantinesAfterAppeal([older, kept], older.action_id);

    expect(rows).toHaveLength(2);
    expect(rows[0]?.appeal).toBe("Requested");
    expect(rows[1]).toEqual(kept);
  });
});
