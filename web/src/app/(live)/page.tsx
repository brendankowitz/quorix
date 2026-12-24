import type { Metadata } from "next";
import { renderHomePage } from "@/app/_routes/homePage";

export const metadata: Metadata = {
  title: { absolute: "Quorix · Markets" },
};

// Rendered per request: the market filter comes from the query string and the data source from the
// environment. Data is cached in the loader.
export const instant = false;

export default async function HomePage({ searchParams }: PageProps<"/">) {
  return renderHomePage("configured", searchParams);
}
