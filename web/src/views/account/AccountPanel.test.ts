import { describe, expect, it } from "vitest";
import type { ContentQuarantine, OwnerAccount } from "@/lib/owner/ownerApi";
import { accountAfterAppeal, accountAfterRefresh, olderPageForOwner, placeOf, quarantinesAfterAppeal } from "./AccountPanel";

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

const account = (rows: readonly ContentQuarantine[], after: string | null): OwnerAccount => ({
  owner_id: "ow_1",
  display_name: "Owner",
  created_at: "2026-03-01T00:00:00Z",
  agents: [],
  passkeys: [],
  email_on_file: false,
  is_moderator: false,
  sanctions: [],
  content_quarantines: rows,
  more_content_quarantines: after !== null,
  content_quarantines_after: after,
});

describe("placeOf", () => {
  const shown = { account: account([{ ...older, action_id: "01first" }], "01first"), older: [older], olderAfter: null };

  it.each(["quarantines", "passkeys", "email", "01first", older.action_id])("says it at %s while that is on the page", (at) => {
    expect(placeOf([at], shown)).toBe(at);
  });

  it.each(["sign-in", "owner", "ag_gone", "01gone"])("says it with the owner when %s is not a place on the page", (at) => {
    expect(placeOf([at], shown)).toBe("owner");
  });

  it("falls back to the section when the row has gone", () => {
    expect(placeOf(["01gone", "quarantines"], shown)).toBe("quarantines");
  });
});

describe("accountAfterAppeal", () => {
  const first = { ...older, action_id: "01first", subject: "th_first" };
  const shown = { account: account([first], "01first"), older: [older], olderAfter: "01older" };

  it("does not add a quarantine that arrived after the page was loaded", () => {
    const arrived = { ...older, action_id: "01new", subject: "th_new" };
    const next = accountAfterAppeal(shown, { ...account([arrived, { ...first, appeal: "Requested" }], "01new"), display_name: "Renamed" });

    expect(next.account.display_name).toBe("Renamed");
    expect(next.account.content_quarantines.map((row) => row.action_id)).toEqual(["01first"]);
    expect(next.account.content_quarantines[0]?.appeal).toBe("Requested");
    expect(next.older.map((row) => row.action_id)).toEqual(["01older"]);
    expect(next.olderAfter).toBe("01older");
    expect(next.account.content_quarantines_after).toBe("01first");
    expect(next.account.more_content_quarantines).toBe(true);
  });

  it("keeps a shown row the new answer no longer has, and does not repeat an older row", () => {
    const next = accountAfterAppeal(shown, account([older], null));

    expect(next.account.content_quarantines.map((row) => row.action_id)).toEqual(["01first"]);
    expect(next.older.map((row) => row.action_id)).toEqual(["01older"]);
    expect([...next.account.content_quarantines, ...next.older].map((row) => row.action_id)).toEqual(["01first", "01older"]);
    expect(next.olderAfter).toBe("01older");
    expect(next.account.content_quarantines_after).toBe("01first");
  });
});

describe("accountAfterRefresh", () => {
  const first = { ...older, action_id: "01first", subject: "th_first" };
  const shown = { account: account([first], "01first"), older: [older], olderAfter: "01older" };
  const other = { ...older, action_id: "01other", subject: "th_other" };

  it("keeps only the new owner's rows and cursor after an appeal when the owner changed", () => {
    const next = accountAfterRefresh(shown, { ...account([other], "01other"), owner_id: "ow_2", display_name: "Other" }, true);

    expect(next.account.owner_id).toBe("ow_2");
    expect(next.account.content_quarantines.map((row) => row.action_id)).toEqual(["01other"]);
    expect(next.older).toEqual([]);
    expect(next.olderAfter).toBe("01other");
    expect(next.account.content_quarantines_after).toBe("01other");
  });

  it("keeps only the new owner's rows and cursor after loading older rows when the owner changed", () => {
    const answer = { ...account([other], "01other"), owner_id: "ow_2", display_name: "Other" };
    const kept = olderPageForOwner(shown, { owner_id: "ow_2", items: [other], next_after: "01more" });
    const next = accountAfterRefresh(shown, answer, false);

    expect(kept).toBeNull();
    expect(next.account.owner_id).toBe("ow_2");
    expect(next.account.content_quarantines.map((row) => row.action_id)).toEqual(["01other"]);
    expect(next.older).toEqual([]);
    expect(next.olderAfter).toBe("01other");
  });

  it("keeps an older page when the account is still the same owner", () => {
    const kept = olderPageForOwner(shown, { owner_id: "ow_1", items: [{ ...older, action_id: "01more" }], next_after: "01end" });

    expect(kept?.older.map((row) => row.action_id)).toEqual(["01older", "01more"]);
    expect(kept?.olderAfter).toBe("01end");
    expect(kept?.account.content_quarantines_missing).toBeUndefined();
  });

  it("keeps saying a row is missing from an older page after the first page was read again", () => {
    const kept = olderPageForOwner(shown, { owner_id: "ow_1", items: [], next_after: null, items_missing: true });
    expect(kept?.account.content_quarantines_missing).toBe(true);

    const answer = { ...account([first], "01first"), content_quarantines_missing: false };
    expect(accountAfterRefresh(kept!, answer, true).account.content_quarantines_missing).toBe(true);
    expect(accountAfterRefresh(kept!, answer, false).account.content_quarantines_missing).toBe(false);
  });
});
