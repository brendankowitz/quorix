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
  // Sample preview pages (/sample) show illustrative data: keep them out of search indexes. The
  // sample layout also sets <meta name="robots" content="noindex, nofollow">.
  async headers() {
    const noIndex = [{ key: "X-Robots-Tag", value: "noindex, nofollow" }];
    return [
      { source: "/sample", headers: noIndex },
      { source: "/sample/:path*", headers: noIndex },
    ];
  },
};

export default nextConfig;
