import { describe, expect, it, vi } from "vitest";
import { createModerationReportsApi } from "./moderationReportsApi";
import { describeFailure, OwnerApiError } from "./ownerApi";

const origin = "https://api.quorix.example";

function fake(status: number, body?: unknown) {
  const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status }));
  return { fetchImpl, api: createModerationReportsApi(origin, fetchImpl) };
}

describe("createModerationReportsApi", () => {
  it("reads the first page with the session cookie and without caching", async () => {
    const { fetchImpl, api } = fake(200, { cases: [], next_cursor: "abc" });

    const page = await api.cases();

    expect(page.next_cursor).toBe("abc");
    expect(fetchImpl).toHaveBeenCalledWith(`${origin}/v1/moderation/reports`, expect.objectContaining({ method: "GET", credentials: "include", cache: "no-store", referrerPolicy: "no-referrer" }));
  });

  it("sends the cursor it was given, encoded", async () => {
    const { fetchImpl, api } = fake(200, { cases: [], next_cursor: null });

    await api.cases("a+b/c=");

    expect(fetchImpl.mock.calls[0]![0]).toBe(`${origin}/v1/moderation/reports?cursor=a%2Bb%2Fc%3D`);
  });

  it("reads the open appeals, first page and next", async () => {
    const { fetchImpl, api } = fake(200, { appeals: [], next_cursor: "a+b", unreadable: 1 });

    const page = await api.appeals();
    fetchImpl.mockResolvedValue(new Response("{}", { status: 200 }));
    await api.appeals(page.next_cursor);

    expect(page.unreadable).toBe(1);
    expect(fetchImpl.mock.calls.map(([url, init]) => [init?.method, url])).toEqual([
      ["GET", `${origin}/v1/moderation/appeals`],
      ["GET", `${origin}/v1/moderation/appeals?cursor=a%2Bb`],
    ]);
  });

  it("sends a removal with its case and reason code", async () => {
    const { fetchImpl, api } = fake(200, { case_id: "c1", target: "th_1", action: "remove", reason_code: "spam", decided_at: "2026-01-01T00:00:00Z", notice_id: "ea_1", removal_id: "ea_2" });

    const decision = await api.decide({ target: "th_1", case_id: "c1", revision: 3 }, "remove", "spam", 2);

    expect(decision.removal_id).toBe("ea_2");
    expect(fetchImpl.mock.calls[0]![0]).toBe(`${origin}/v1/moderation/reports/decision`);
    expect(JSON.parse(fetchImpl.mock.calls[0]![1]!.body as string)).toEqual({ target: "th_1", case_id: "c1", revision: 3, action: "remove", reason_code: "spam", version: 2 });
  });

  it("sends a dismissal without a reason code", async () => {
    const { fetchImpl, api } = fake(200, {});

    await api.decide({ target: "th_1", case_id: "c1", revision: 3 }, "dismiss", null);

    expect(JSON.parse(fetchImpl.mock.calls[0]![1]!.body as string)).toEqual({ target: "th_1", case_id: "c1", revision: 3, action: "dismiss" });
  });

  it("throws the API's refusal with its sentence and the fields it named", async () => {
    const { api } = fake(409, { code: "conflict", detail: "This case was already decided differently, and that decision stands. Read the queue again.", errors: [{ path: "action", message: "Read the queue." }, { path: 3 }] });

    const error = await api.decide({ target: "th_1", case_id: "c1", revision: 3 }, "warn", "spam").catch((e: unknown) => e);

    expect(error).toBeInstanceOf(OwnerApiError);
    expect((error as OwnerApiError).status).toBe(409);
    expect(describeFailure(error)).toBe("This case was already decided differently, and that decision stands. Read the queue again. action: Read the queue.");
  });

  it("reports a refusal that is not JSON by its status", async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(new Response("<html>", { status: 502 }));

    const error = await createModerationReportsApi(origin, fetchImpl).cases().catch((e: unknown) => e);

    expect((error as OwnerApiError).message).toBe("The API answered 502.");
  });
});
