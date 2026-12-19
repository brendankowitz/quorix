import { connection } from "next/server";
import { redirectToApiDocument } from "@/lib/apiOrigin";

// The API origin comes from the environment at request time, never from the build.
export async function GET(): Promise<Response> {
  await connection();
  return redirectToApiDocument("/llms.txt");
}
