import type { NextConfig } from "next";
import createNextIntlPlugin from "next-intl/plugin";

const withNextIntl = createNextIntlPlugin("./src/i18n/request.ts");

const nextConfig: NextConfig = {
  output: "standalone",
  devIndicators: false,
  // Without these two "next dev" writes an AGENTS.md file into this directory
  agentRules: false,
  experimental: { agentUpgrade: false },
  serverExternalPackages: [],
  images: {
    // Admins enter cover addresses from any host. The browser loads them
    // directly, so the server never fetches an address that a user typed in.
    unoptimized: true,
  },
};

export default withNextIntl(nextConfig);
