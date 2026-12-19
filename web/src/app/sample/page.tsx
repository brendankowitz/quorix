import type { Metadata } from "next";
import { renderHomePage } from "@/app/_routes/homePage";

export const metadata: Metadata = {
  title: { absolute: "Sample data · Quorix · Markets" },
};

// Rendered per request: the market filter comes from the query string. Always the sample fixtures.
export const instant = false;

export default async function SampleHomePage({ searchParams }: PageProps<"/sample">) {
  return renderHomePage("sample", searchParams);
}
