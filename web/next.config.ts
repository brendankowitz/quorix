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
};

export default nextConfig;
