import type { Metadata } from "next";
import { SampleBanner } from "@/components/layout/SampleBanner";

// Sample pages are a demo of the site on illustrative data: never indexed (the X-Robots-Tag header
// in next.config.ts says the same), titled as sample, and without a canonical link to a live page.
export const metadata: Metadata = {
  title: { default: "Sample data", template: "%s · Sample data · Quorix" },
  robots: { index: false, follow: false },
};

export default function SampleLayout({ children }: LayoutProps<"/sample">) {
  return (
    <>
      <SampleBanner />
      {children}
    </>
  );
}
