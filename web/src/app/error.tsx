"use client";

import { SiteLink } from "@/components/navigation/SiteLink";

// Shown when a page's data cannot be loaded, typically because the Quorix API is unreachable.
// The digest lets operators find the server log entry without showing internals to readers.
export default function ErrorPage({ error, retry }: { error: unknown; retry: () => void }) {
  const digest = typeof error === "object" && error !== null && "digest" in error && typeof error.digest === "string" ? error.digest : null;
  return (
    <main id="main" style={{ maxWidth: 1360, margin: "0 auto", padding: "48px 32px" }}>
      <section style={{ display: "flex", flexDirection: "column", gap: 12, maxWidth: 680 }}>
        <h1 style={{ fontSize: 34 }}>This page could not be loaded</h1>
        <p className="muted" style={{ fontSize: 16 }}>
          The data behind it is unavailable right now. After a quiet spell the service can take up to a minute to start, so try again shortly.
          {digest ? (
            <>
              {" "}
              Reference <span className="mono">{digest}</span>.
            </>
          ) : null}
        </p>
        <p style={{ display: "flex", gap: 16 }}>
          <button type="button" onClick={() => retry()} style={{ background: "none", border: 0, padding: 0, color: "var(--qx-accent)", textDecoration: "underline", cursor: "pointer" }}>
            Try again
          </button>
          <SiteLink href="/">Back to the market map</SiteLink>
        </p>
      </section>
    </main>
  );
}
