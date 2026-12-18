import type { ReactNode } from "react";
import styles from "./DataTable.module.css";

interface ChartTableProps {
  /** Caption read by screen readers and shown above the table when it is open. */
  readonly caption: string;
  readonly columns: readonly string[];
  readonly rows: readonly (readonly ReactNode[])[];
  readonly summary?: string;
  readonly className?: string;
}

/**
 * The table behind a chart (WCAG 2.2 AA: every chart has a data alternative). A native
 * <details> element, so it opens with the keyboard and works without JavaScript.
 */
export function ChartTable({ caption, columns, rows, summary = "View as table", className }: ChartTableProps) {
  return (
    <details className={`${styles.details}${className ? ` ${className}` : ""}`}>
      <summary className={styles.summary}>{summary}</summary>
      <div className={styles.scroll}>
        <table className={`${styles.table} num`}>
          <caption className={styles.caption}>{caption}</caption>
          <thead>
            <tr>
              {columns.map((c) => (
                <th key={c} scope="col">
                  {c}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row, i) => (
              <tr key={i}>
                {row.map((cell, j) => (j === 0 ? <th key={j} scope="row">{cell}</th> : <td key={j}>{cell}</td>))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </details>
  );
}
