import type { FullResult, Suite, TestCase } from "@playwright/test/reporter";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import OwnerTestsGuard from "../e2e/ownerTestsGuard";

function testCase(project: string, file: string, outcome: ReturnType<TestCase["outcome"]>): TestCase {
  return {
    parent: { project: () => ({ name: project }) },
    location: { file: `/repo/web/e2e/${file}`, line: 1, column: 1 },
    outcome: () => outcome,
  } as unknown as TestCase;
}

function end(tests: TestCase[], status: FullResult["status"] = "passed") {
  const guard = new OwnerTestsGuard();
  guard.onBegin({} as never, { allTests: () => tests } as Suite);
  return guard.onEnd({ status } as FullResult);
}

describe("the CI guard on the owner sign-in browser tests", () => {
  beforeEach(() => vi.spyOn(console, "log").mockImplementation(() => undefined));
  afterEach(() => vi.restoreAllMocks());

  it("accepts a run where every desktop owner test ran and only the phone ones were skipped", async () => {
    const tests = [testCase("desktop", "owner.spec.ts", "expected"), testCase("desktop", "owner.spec.ts", "flaky"), testCase("phone", "owner.spec.ts", "skipped")];

    await expect(end(tests)).resolves.toBeUndefined();
  });

  it("fails a passing run that skipped a desktop owner test", async () => {
    const tests = [testCase("desktop", "owner.spec.ts", "expected"), testCase("desktop", "owner.spec.ts", "skipped")];

    await expect(end(tests)).resolves.toEqual({ status: "failed" });
  });

  it("fails a passing run that found no desktop owner test", async () => {
    const tests = [testCase("desktop", "smoke.spec.ts", "expected"), testCase("phone", "owner.spec.ts", "skipped")];

    await expect(end(tests)).resolves.toEqual({ status: "failed" });
  });

  it("leaves a run that already failed to report its own failure", async () => {
    await expect(end([testCase("desktop", "owner.spec.ts", "skipped")], "failed")).resolves.toBeUndefined();
  });
});
