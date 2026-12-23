import type { Metadata } from "next";
import { connection } from "next/server";
import { renderLeaderboards } from "@/app/_routes/leaderboards";

export const metadata: Metadata = { title: "Leaderboards" };

// Nothing in this page's address varies, so without connection() the build would render it once, with whatever data
// source the build machine has.
export const instant = false;

export default async function Page() {
  await connection();
  return renderLeaderboards("configured");
}
