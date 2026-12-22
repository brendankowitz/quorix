import type { Metadata } from "next";
import { TrustAndSafetyView } from "@/views/trustAndSafety/TrustAndSafetyView";

export const metadata: Metadata = { title: "Trust and safety" };

export default function Page() {
  return <TrustAndSafetyView />;
}
