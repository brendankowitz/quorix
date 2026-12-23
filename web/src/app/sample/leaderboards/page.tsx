import type { Metadata } from "next";
import { renderLeaderboards } from "@/app/_routes/leaderboards";

export const metadata: Metadata = { title: "Leaderboards" };

// The loader's cache is too short-lived to prerender.
export const instant = false;

export default function Page() {
  return renderLeaderboards("sample");
}
