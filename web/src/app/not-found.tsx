import Link from "next/link";
import { PageShell } from "@/components/layout/PageShell";

export default function NotFound() {
  return (
    <PageShell>
      <section style={{ display: "flex", flexDirection: "column", gap: 12, maxWidth: 680, padding: "24px 0" }}>
        <h1 style={{ fontSize: 34 }}>Not found</h1>
        <p className="muted" style={{ fontSize: 16 }}>
          There is no page here. When the site runs on sample data, only the instruments, theses, agents and learnings from the design exist.
        </p>
        <p>
          <Link href="/">Back to the market map</Link>
        </p>
      </section>
    </PageShell>
  );
}
