import Link from "next/link";
import type { Route } from "next";
import { samplePath } from "@/lib/sitePaths";
import styles from "./SampleDataLink.module.css";

export const SAMPLE_DATA_LINK_TEXT = "See what this looks like with sample data \u2192";

interface SampleDataLinkProps {
  /** The live-site path of the page whose sample copy to open, such as `/` or `/?market=asx`. */
  readonly path: Route;
  /**
   * True when the page already shows sample data (fixture mode, or a page under `/sample`): the link
   * is then omitted, since the reader is already looking at the sample.
   */
  readonly dataIsSample: boolean;
}

/** Added to an empty state that exists because the live platform has no data yet: opens the same section in sample mode. */
export function SampleDataLink({ path, dataIsSample }: SampleDataLinkProps) {
  if (dataIsSample) {
    return null;
  }
  return (
    <Link href={samplePath(path)} className={styles.link} data-sample-link="">
      {SAMPLE_DATA_LINK_TEXT}
    </Link>
  );
}
