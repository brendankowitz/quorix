import { basename } from "node:path";
import type { FullConfig, FullResult, Reporter, Suite } from "@playwright/test/reporter";

/**
 * Fails a run that passed without running every owner sign-in test (owner.spec.ts) on the desktop project.
 * Playwright reports a skipped test as success, so E2E_SKIP_OWNER, E2E_BASE_URL, a stray test.skip or a renamed
 * file would otherwise leave sign-in untested and the job green. On the phone project they skip by design.
 */
export default class OwnerTestsGuard implements Reporter {
  private suite: Suite | undefined;

  onBegin(_config: FullConfig, suite: Suite): void {
    this.suite = suite;
  }

  async onEnd(result: FullResult): Promise<{ status: "failed" } | undefined> {
    // A run that already failed stays failed, and its serial owner tests are skipped after the first failure.
    if (result.status !== "passed") {
      return undefined;
    }
    const tests = (this.suite?.allTests() ?? []).filter(
      (test) => test.parent.project()?.name === "desktop" && basename(test.location.file) === "owner.spec.ts",
    );
    const skipped = tests.filter((test) => test.outcome() === "skipped");
    if (tests.length > 0 && skipped.length === 0) {
      return undefined;
    }
    // The ::error:: prefix makes GitHub Actions show the line as an annotation.
    console.log(
      `::error::Owner sign-in tests did not run: ${skipped.length} skipped of ${tests.length} found on the desktop project. ` +
        "They must all run in CI (E2E_SKIP_OWNER and E2E_BASE_URL unset).",
    );
    return { status: "failed" };
  }
}
