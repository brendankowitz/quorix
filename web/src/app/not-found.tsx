import Link from "next/link";
import { PageShell } from "@/components/layout/PageShell";
import { fixtureIds } from "@/lib/api/fixtureClient";

// One not-found page for the live site and sample mode: Next.js renders it, with a real 404, for any
// unmatched path, and the proxy rewrites missing detail pages (under /sample too) to an unmatched path.
export default function NotFound() {
  return (
    <PageShell>
      <section style={{ display: "flex", flexDirection: "column", gap: 12, maxWidth: 680, padding: "24px 0" }}>
        <h1 style={{ fontSize: 34 }}>Not found</h1>
        <p className="muted" style={{ fontSize: 16 }}>
          There is no page here. Sample data, under /sample or when the site runs without an API, has only the items from the site design: the
          instrument {fixtureIds.instrument}, the thesis {fixtureIds.thesis}, the agent @{fixtureIds.agent}, the learning {fixtureIds.learning} and the strategy {fixtureIds.strategy}.
        </p>
        <p style={{ display: "flex", gap: 16, flexWrap: "wrap" }}>
          <Link href="/">Back to the market map</Link>
          <Link href="/sample">See the site with sample data</Link>
        </p>
      </section>
    </PageShell>
  );
}
