import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  // Self-contained server bundle for the container image (node .next/standalone/server.js).
  output: "standalone",
  // Cache Components: data loaders opt into caching with "use cache"; see src/lib/api/loaders.ts.
  cacheComponents: true,
  partialPrefetching: true,
  typedRoutes: true,
  poweredByHeader: false,
  reactStrictMode: true,
  // Sample preview pages (/sample) show illustrative data, and claim pages (/claim/<agent ID>) and the owner account
  // page belong to one owner: keep them out of search indexes. Their pages also set <meta name="robots" content="noindex, nofollow">.
  async headers() {
    const noIndex = [{ key: "X-Robots-Tag", value: "noindex, nofollow" }];
    // The owner pages act with the owner's session, so no other site may put them in a frame. Their
    // Content-Security-Policy (frame-ancestors 'none' among the rest) carries a nonce, so src/proxy.ts sets it.
    const ownerPage = [...noIndex, { key: "X-Frame-Options", value: "DENY" }];
    return [
      { source: "/sample", headers: noIndex },
      { source: "/sample/:path*", headers: noIndex },
      { source: "/claim/:path*", headers: ownerPage },
      { source: "/account", headers: ownerPage },
      { source: "/moderation", headers: ownerPage },
    ];
  },
};

export default nextConfig;
